using System.Collections.Frozen;
using System.Reflection;

namespace DRN.Framework.Hosting.Endpoints;

/// <summary>Associates a generated Razor page collection with its host program.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public abstract class HostedPagesAttribute<TProgram> : Attribute
{
    internal abstract IReadOnlyCollection<string> Pages { get; }

    internal static IReadOnlyCollection<string>? GetProgramPages() =>
        typeof(TProgram).Assembly.GetCustomAttribute<HostedPagesAttribute<TProgram>>()?.Pages;
}

/// <summary>Generated for each hosted program to supply its page collection, including authored shortcuts.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class HostedPagesAttribute<TProgram, TPages> : HostedPagesAttribute<TProgram>
    where TPages : PageCollectionBase<TPages>, new()
{
    internal override IReadOnlyCollection<string> Pages => PageCollectionBase<TPages>.PageCollection.All;
}

[SuppressMessage("ReSharper", "StaticMemberInGenericType")]
public abstract class PageCollectionBase<TPageCollection>
    where TPageCollection : PageCollectionBase<TPageCollection>, new()
{
    public static TPageCollection PageCollection { get; } = new();

    [SuppressMessage("SonarQube", "S2743", Justification = "Each concrete page collection caches the paths discovered from its own PageCollection instance.")]
    private static readonly Lazy<FrozenSet<string>> AllPages = new(() =>
        PageForBase.GetPages(PageCollection).ToFrozenSet(StringComparer.OrdinalIgnoreCase));

    /// <summary>Immutable Razor identities and authored shortcuts. Assign DrnPageOptions.AppPages to select custom browser paths.</summary>
    public IReadOnlySet<string> All => AllPages.Value;
}
