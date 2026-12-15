using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Hosting.Auth.Policies;
using DRN.Framework.Hosting.Identity;
using DRN.Framework.Hosting.Logging;
using DRN.Framework.Utils.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Auth;

public partial class DrnSignInManagerTests
{
    public sealed class ProjectRole : IdentityRole;

    private sealed record RecordedLogEntry(LogLevel Level, EventId EventId, IReadOnlyList<KeyValuePair<string, object?>> Properties, string Message)
    {
        public object? Property(string key) => Properties.Single(pair => pair.Key == key).Value;
    }

    private sealed class RecordingLogger<TCategory>(LogLevel minLevel = LogLevel.Trace) : ILogger<TCategory>
    {
        public List<RecordedLogEntry> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= minLevel;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            IReadOnlyList<KeyValuePair<string, object?>> properties = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.ToArray()
                : [];
            Entries.Add(new RecordedLogEntry(logLevel, eventId, properties, formatter(state, exception)));
        }

        public RecordedLogEntry[] ByEvent(EventId eventId) =>
            Entries.Where(entry => entry.EventId.Id == eventId.Id && entry.EventId.Name == eventId.Name).ToArray();
    }

    private sealed class TestSignInManager(UserManager<IdentityUser> users, IHttpContextAccessor accessor,
        IUserClaimsPrincipalFactory<IdentityUser> factory, IOptions<IdentityOptions> options, ILogger<DrnSignInManager<IdentityUser>> logger,
        IAuthenticationSchemeProvider schemes, IUserConfirmation<IdentityUser> confirmation, AuthenticationClaimConfig config)
        : DrnSignInManager<IdentityUser>(users, accessor, factory, options, logger, schemes, confirmation, config)
    {
        public int VerifiedSignIns { get; private set; }
        public int LockoutCallbacks { get; private set; }
        internal int ForcedSignOuts { get; private set; }
        public Action<IdentityUser>? OnVerified { get; set; }

        public override Task SignOutAsync()
        {
            if (IsForcedSignOut) ForcedSignOuts++;
            return base.SignOutAsync();
        }

        protected override Task<SignInResult> LockedOut(IdentityUser user)
        {
            LockoutCallbacks++;
            return base.LockedOut(user);
        }

        protected override Task OnTwoFactorSignInVerifiedAsync(IdentityUser user)
        {
            VerifiedSignIns++;
            OnVerified?.Invoke(user);
            return Task.CompletedTask;
        }
    }

    private sealed class SingleLoggerProvider(ILogger logger, Func<string, bool>? categoryFilter = null) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) =>
            categoryFilter == null || categoryFilter(categoryName)
                ? logger
                : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public void Dispose() { }
    }

    private sealed class SignInFixture : IDisposable
    {
        private readonly ServiceProvider _services;
        private readonly UserManager<IdentityUser> _users;
        public IdentityUser User { get; } = new() { Id = "user", UserName = "User" };
        public ClaimsIdentity FactoryIdentity { get; set; }
        [IgnoreLog, Sensitive(false, Justification = "Mock authentication service, not credentials.")]
        public IAuthenticationService Authentication { get; } = Substitute.For<IAuthenticationService>();
        internal IUserTwoFactorRecoveryCodeStore<IdentityUser> RecoveryStore { get; }
        internal IAuthenticationSchemeProvider Schemes { get; } = Substitute.For<IAuthenticationSchemeProvider>();
        internal IUserConfirmation<IdentityUser> Confirmation { get; } = Substitute.For<IUserConfirmation<IdentityUser>>();
        public ScopedUser ScopedUser { get; }
        public DefaultHttpContext Http { get; }
        public TestSignInManager Manager { get; }
        internal bool FailCommit { get; set; }
        internal bool Committed { get; private set; }
        internal SignInResult? Decision { get; private set; }
        internal Action? BeforeCommit { get; set; }
        private bool _attemptActive;

        public SignInFixture(AuthenticationClaimConfig config, ILogger<DrnSignInManager<IdentityUser>>? logger = null,
            bool enableLockout = false, Action<IdentityOptions>? configureOptions = null, bool enablePasswordTwoFactor = false,
            bool mismatchedProvider = false, IPasswordHasher<IdentityUser>? passwordHasher = null)
        {
            Http = new DefaultHttpContext();
            ScopedUser = new ScopedUser(config);
            var accessor = Substitute.For<IHttpContextAccessor>();
            accessor.HttpContext.Returns(Http);
            var services = new ServiceCollection().AddSingleton(Authentication).AddSingleton(accessor).AddSingleton<IScopedUser>(ScopedUser);
            if (passwordHasher != null)
                services.AddSingleton(passwordHasher);
            services.AddLogging(logging =>
            {
                logging.SetMinimumLevel(LogLevel.Trace);
                if (logger != null)
                    logging.AddProvider(new SingleLoggerProvider(logger,
                        category => IdentityScopedLoggerProvider.ResolveEventList(category) == "IdentitySignInEvents"));
            });
            services.AddIdentityEventCapture();
            var store = CreateUserStore(enableLockout, enablePasswordTwoFactor);
            store.GetUserIdAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>()).Returns(call => ((IdentityUser)call[0]).Id);
            store.FindByIdAsync(User.Id, Arg.Any<CancellationToken>()).Returns(User);
            store.GetUserNameAsync(User, Arg.Any<CancellationToken>()).Returns(User.UserName);
            store.FindByNameAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((IdentityUser?)null);
            store.FindByNameAsync("USER", Arg.Any<CancellationToken>()).Returns(User);
            store.UpdateAsync(Arg.Any<IdentityUser>(), Arg.Any<CancellationToken>()).Returns(IdentityResult.Success);
            RecoveryStore = (IUserTwoFactorRecoveryCodeStore<IdentityUser>)store;
            RecoveryStore.RedeemCodeAsync(User, "valid-recovery", Arg.Any<CancellationToken>()).Returns(true);
            if (store is IUserLockoutStore<IdentityUser> lockout)
            {
                lockout.GetLockoutEnabledAsync(User, Arg.Any<CancellationToken>()).Returns(_ => User.LockoutEnabled);
                lockout.GetLockoutEndDateAsync(User, Arg.Any<CancellationToken>()).Returns(_ => User.LockoutEnd);
                lockout.GetAccessFailedCountAsync(User, Arg.Any<CancellationToken>()).Returns(_ => User.AccessFailedCount);
                lockout.IncrementAccessFailedCountAsync(User, Arg.Any<CancellationToken>()).Returns(_ => ++User.AccessFailedCount);
                lockout.When(x => x.ResetAccessFailedCountAsync(User, Arg.Any<CancellationToken>())).Do(_ => User.AccessFailedCount = 0);
                lockout.When(x => x.SetLockoutEndDateAsync(User, Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>()))
                    .Do(call => User.LockoutEnd = call.ArgAt<DateTimeOffset?>(1));
            }
            if (enablePasswordTwoFactor)
            {
                User.LockoutEnabled = true;
                var attempts = (IIdentityAttemptStore<IdentityUser>)store;
                attempts.IsAttemptActive.Returns(_ => _attemptActive);
                attempts.ExecuteAttemptAsync(User, Arg.Any<Func<Task<SignInResult>>>(), Arg.Any<CancellationToken>())
                    .Returns(call => ExecuteAttemptAsync(call.Arg<Func<Task<SignInResult>>>()));
                // The authenticator's nested verification runs inside the sign-in attempt.
                attempts.ExecuteAttemptAsync(User, Arg.Any<Func<Task<bool>>>(), Arg.Any<CancellationToken>())
                    .Returns(call => call.Arg<Func<Task<bool>>>()());
                var passwordHash = new Lazy<string>(() => new PasswordHasher<IdentityUser>().HashPassword(User, "Password!1"));
                var passwordStore = (IUserPasswordStore<IdentityUser>)store;
                passwordStore.GetPasswordHashAsync(User, Arg.Any<CancellationToken>()).Returns(_ => passwordHash.Value);
                passwordStore.HasPasswordAsync(User, Arg.Any<CancellationToken>()).Returns(true);
                var twoFactorStore = (IUserTwoFactorStore<IdentityUser>)store;
                twoFactorStore.GetTwoFactorEnabledAsync(User, Arg.Any<CancellationToken>()).Returns(true);
            }
            var providerStore = mismatchedProvider ? Substitute.For<IIdentityAttemptStore<IdentityUser>>() : store;
            services.AddSingleton(new DrnAuthenticatorTokenProvider<IdentityUser>(providerStore, TimeProvider.System));
            services.AddSingleton(store).AddIdentityCore<IdentityUser>(options =>
            {
                options.ClaimsIdentity.UserIdClaimType = config.Subject.Type;
                configureOptions?.Invoke(options);
            });
            _services = services.BuildServiceProvider();
            Http.RequestServices = _services;
            _users = _services.GetRequiredService<UserManager<IdentityUser>>();
            _users.Options.Tokens.ProviderMap[_users.Options.Tokens.AuthenticatorTokenProvider] =
                new TokenProviderDescriptor(typeof(DrnAuthenticatorTokenProvider<IdentityUser>));
            var factorProvider = Substitute.For<IUserTwoFactorTokenProvider<IdentityUser>>();
            factorProvider.ValidateAsync("TwoFactor", "123456", _users, User).Returns(true);
            if (enablePasswordTwoFactor)
                factorProvider.CanGenerateTwoFactorTokenAsync(_users, User).Returns(true);
            _users.RegisterTokenProvider(_users.Options.Tokens.AuthenticatorTokenProvider, factorProvider);
            _users.RegisterTokenProvider("Email", factorProvider);
            FactoryIdentity = new ClaimsIdentity([new Claim(config.Subject.Type, User.Id), new Claim(ClaimTypes.Name, "User")],
                IdentityConstants.ApplicationScheme);
            var factory = Substitute.For<IUserClaimsPrincipalFactory<IdentityUser>>();
            factory.CreateAsync(User).Returns(_ => new ClaimsPrincipal(FactoryIdentity.Clone()));
            Schemes.GetSchemeAsync(Arg.Any<string>()).Returns((AuthenticationScheme?)null);
            Manager = new TestSignInManager(_users, accessor, factory,
                _services.GetRequiredService<IOptions<IdentityOptions>>(),
                _services.GetRequiredService<ILogger<DrnSignInManager<IdentityUser>>>(),
                Schemes, Confirmation, config);
        }

        private async Task<SignInResult> ExecuteAttemptAsync(Func<Task<SignInResult>> attempt)
        {
            _attemptActive = true;
            Committed = false;
            Decision = null;
            try
            {
                var result = await attempt();
                Decision = result;
                BeforeCommit?.Invoke();
                if (FailCommit) throw new InvalidOperationException("Commit failed.");
                Committed = true;
                return result;
            }
            finally
            {
                _attemptActive = false;
            }
        }

        private static IUserStore<IdentityUser> CreateUserStore(bool enableLockout, bool enablePasswordTwoFactor)
        {
            if (enablePasswordTwoFactor)
                return (IUserStore<IdentityUser>)Substitute.For(
                [
                    typeof(IIdentityAttemptStore<IdentityUser>),
                    typeof(IUserTwoFactorRecoveryCodeStore<IdentityUser>),
                    typeof(IUserLockoutStore<IdentityUser>),
                    typeof(IUserPasswordStore<IdentityUser>),
                    typeof(IUserLoginStore<IdentityUser>),
                    typeof(IUserTwoFactorStore<IdentityUser>)
                ], []);

            return enableLockout
                ? Substitute.For<IUserTwoFactorRecoveryCodeStore<IdentityUser>, IUserLockoutStore<IdentityUser>>()
                : Substitute.For<IUserStore<IdentityUser>, IUserTwoFactorRecoveryCodeStore<IdentityUser>>();
        }

        public IUserTwoFactorTokenProvider<IdentityUser> ConfigurePasswordMfa(bool enforced)
        {
            User.LockoutEnabled = true;
            User.AccessFailedCount = 2;
            if (enforced)
                _services.GetRequiredService<IOptions<AuthorizationOptions>>().Value.DefaultPolicy =
                    new AuthorizationPolicyBuilder().AddRequirements(new MfaRequirement()).Build();

            var provider = Substitute.For<IUserTwoFactorTokenProvider<IdentityUser>>();
            _users.RegisterTokenProvider(_users.Options.Tokens.AuthenticatorTokenProvider, provider);
            _users.RegisterTokenProvider(TokenOptions.DefaultEmailProvider, Substitute.For<IUserTwoFactorTokenProvider<IdentityUser>>());
            return provider;
        }

        public void SetPendingTwoFactorUser(string? provider = null)
        {
            var scheme = IdentityConstants.TwoFactorUserIdScheme;
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, User.Id)], scheme);
            if (provider != null) identity.AddClaim(new Claim(ClaimTypes.AuthenticationMethod, provider));
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), scheme);
            Authentication.AuthenticateAsync(Http, scheme).Returns(AuthenticateResult.Success(ticket));
        }

        public void Dispose() => _services.Dispose();
    }
}
