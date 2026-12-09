using System.Diagnostics;
using System.Text.Encodings.Web;
using DRN.Framework.Hosting.Endpoints;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.Options;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Endpoints;

public class PageUtilsTests
{
    [Theory]
    [DataInlineUnit(false, "")]
    [DataInlineUnit(true, "")]
    [DataInlineUnit(true, "/gateway")]
    public async Task Rendering_Should_Generate_Endpoint_Links_With_The_Parent_PathBase(bool withParent, string pathBase)
    {
        const string pagePath = "/Pages/ScopeProbe.cshtml";
        var endpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/ScopeProbe"), 0,
            new EndpointMetadataCollection(new PageActionDescriptor { RelativePath = pagePath },
                new RouteNameMetadata("scope-probe")), "ScopeProbe");
        var services = new ServiceCollection();
        services.AddLogging().AddMvc();
        services.AddSingleton<EndpointDataSource>(new DefaultEndpointDataSource(endpoint));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var parent = withParent ? new DefaultHttpContext() : null;
        var parentEndpoint = new Endpoint(_ => Task.CompletedTask, EndpointMetadataCollection.Empty, "Parent");
        if (parent != null)
        {
            parent.Request.PathBase = pathBase;
            parent.SetEndpoint(parentEndpoint);
        }

        var page = new ProbePage(async razorPage =>
        {
            var viewContext = razorPage.ViewContext;
            var urlHelper = viewContext.HttpContext.RequestServices.GetRequiredService<IUrlHelperFactory>()
                .GetUrlHelper(viewContext);
            await razorPage.Output.WriteAsync(urlHelper.RouteUrl("scope-probe"));
        }) { Path = pagePath };
        var viewEngine = Substitute.For<IRazorViewEngine>();
        using var diagnostics = new DiagnosticListener(nameof(PageUtilsTests));
        var view = new RazorView(viewEngine, Substitute.For<IRazorPageActivator>(), [], page, HtmlEncoder.Default, diagnostics);
        viewEngine.GetView(null, pagePath, true).Returns(ViewEngineResult.Found(pagePath, view));
        var accessor = Substitute.For<IEndpointAccessor>();
        accessor.PageEndpointByPaths.Returns(new Dictionary<string, PageEndpoint> { [pagePath] = new([endpoint]) });
        var pageUtils = new PageUtils(Substitute.For<ITempDataProvider>(), viewEngine, accessor,
            new EmptyModelMetadataProvider(), Options.Create(new FormOptions()), provider.GetRequiredService<IServiceScopeFactory>());

        (await pageUtils.RenderPageAsync(pagePath, new ProbePageModel(), parent)).Should().Be(pathBase + "/ScopeProbe");
        if (parent != null)
        {
            parent.GetEndpoint().Should().BeSameAs(parentEndpoint);
            parent.Request.PathBase.Value.Should().Be(pathBase);
        }
    }

    [Theory]
    [DataInlineUnit(false, false)]
    [DataInlineUnit(false, true)]
    [DataInlineUnit(true, false)]
    [DataInlineUnit(true, true)]
    public async Task Rendering_Should_Support_Layouts_And_Await_Child_Scope_Disposal(bool withLayout, bool renderingFails)
    {
        const string pagePath = "/Pages/ScopeProbe.cshtml";
        const string viewStartPath = "/Pages/_ViewStart.cshtml";
        const string layoutPath = "/Pages/Shared/_ProbeLayout.cshtml";
        var services = new ServiceCollection();
        services.AddLogging().AddMvc();
        services.AddScoped<SyncDisposable>(_ => new SyncDisposable());
        services.AddScoped<AsyncDisposable>(_ => new AsyncDisposable());
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var parentScope = provider.CreateAsyncScope();
        var parentSync = parentScope.ServiceProvider.GetRequiredService<SyncDisposable>();
        var parentAsync = parentScope.ServiceProvider.GetRequiredService<AsyncDisposable>();
        var parent = new DefaultHttpContext { RequestServices = parentScope.ServiceProvider };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new InvalidOperationException("Rendering failed.");
        SyncDisposable? childSync = null;
        AsyncDisposable? childAsync = null;
        var page = new ProbePage(async razorPage =>
        {
            var requestServices = razorPage.ViewContext.HttpContext.RequestServices;
            childSync = requestServices.GetRequiredService<SyncDisposable>();
            childAsync = requestServices.GetRequiredService<AsyncDisposable>();
            childAsync.DisposalGate = release.Task;
            if (renderingFails)
                throw failure;
            await razorPage.Output.WriteAsync("Rendered page");
        }) { Path = pagePath };
        var viewEngine = Substitute.For<IRazorViewEngine>();
        var viewStart = new ProbeViewStart(layoutPath) { Path = viewStartPath };
        var layout = new ProbeLayout { Path = layoutPath };
        viewEngine.GetAbsolutePath(viewStartPath, layoutPath).Returns(layoutPath);
        viewEngine.GetPage(pagePath, layoutPath).Returns(new RazorPageResult(layoutPath, layout));
        using var diagnostics = new DiagnosticListener(nameof(PageUtilsTests));
        var view = new RazorView(viewEngine, Substitute.For<IRazorPageActivator>(), withLayout ? [viewStart] : [],
            page, HtmlEncoder.Default, diagnostics);
        viewEngine.GetView(null, pagePath, true).Returns(ViewEngineResult.Found(pagePath, view));
        var accessor = Substitute.For<IEndpointAccessor>();
        var endpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/ScopeProbe"), 0,
            new EndpointMetadataCollection(new PageActionDescriptor { RelativePath = pagePath }), "ScopeProbe");
        accessor.PageEndpointByPaths.Returns(new Dictionary<string, PageEndpoint>
        {
            [pagePath] = new([endpoint])
        });
        var pageUtils = new PageUtils(Substitute.For<ITempDataProvider>(), viewEngine, accessor,
            new EmptyModelMetadataProvider(), Options.Create(new FormOptions()), provider.GetRequiredService<IServiceScopeFactory>());

        var renderTask = pageUtils.RenderPageAsync(pagePath, new ProbePageModel(), parent);
        bool completedBeforeCleanup;
        try
        {
            childAsync.Should().NotBeNull();
            await Task.WhenAny(renderTask, childAsync.DisposalStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));
            completedBeforeCleanup = renderTask.IsCompleted;
        }
        finally
        {
            release.TrySetResult();
        }

        if (renderingFails)
        {
            Func<Task> render = () => renderTask.WaitAsync(TimeSpan.FromSeconds(5));
            (await render.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        }
        else
            (await renderTask.WaitAsync(TimeSpan.FromSeconds(5))).Should()
                .Be(withLayout ? "<main>Rendered page</main>" : "Rendered page");

        viewStart.Executed.Should().Be(withLayout);
        completedBeforeCleanup.Should().BeFalse("rendering must await asynchronous scope cleanup");
        childSync.Should().NotBeNull().And.NotBeSameAs(parentSync);
        childSync.DisposeCount.Should().Be(1);
        childAsync.Should().NotBeSameAs(parentAsync);
        childAsync.DisposeCount.Should().Be(1);
        childAsync.Disposed.Should().BeTrue();
        parentSync.DisposeCount.Should().Be(0);
        parentAsync.DisposeCount.Should().Be(0);
        parent.RequestServices.GetRequiredService<SyncDisposable>().Should().BeSameAs(parentSync);
    }

    [Fact]
    public async Task Rendering_With_Configure_Should_Activate_Declared_PageModel_Subclass_And_Reject_Incompatible_Models()
    {
        const string derivedPath = "/Pages/DerivedProbe.cshtml";
        const string incompatiblePath = "/Pages/IncompatibleProbe.cshtml";
        var derivedEndpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/DerivedProbe"), 0,
            new EndpointMetadataCollection(new PageActionDescriptor { RelativePath = derivedPath }), "DerivedProbe");
        var incompatibleEndpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/IncompatibleProbe"), 0,
            new EndpointMetadataCollection(new PageActionDescriptor { RelativePath = incompatiblePath }), "IncompatibleProbe");
        var services = new ServiceCollection();
        services.AddLogging().AddMvc();
        services.AddScoped(_ => new ProbeDependency("from-di"));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        var parent = new DefaultHttpContext { TraceIdentifier = "parent-trace-id" };

        var derivedPage = new DerivedProbePage { Path = derivedPath };
        var incompatiblePage = new IncompatibleProbePage { Path = incompatiblePath };
        var viewEngine = Substitute.For<IRazorViewEngine>();
        using var diagnostics = new DiagnosticListener(nameof(PageUtilsTests));
        viewEngine.GetView(null, derivedPath, true).Returns(ViewEngineResult.Found(derivedPath,
            new RazorView(viewEngine, Substitute.For<IRazorPageActivator>(), [], derivedPage, HtmlEncoder.Default, diagnostics)));
        viewEngine.GetView(null, incompatiblePath, true).Returns(ViewEngineResult.Found(incompatiblePath,
            new RazorView(viewEngine, Substitute.For<IRazorPageActivator>(), [], incompatiblePage, HtmlEncoder.Default, diagnostics)));
        var accessor = Substitute.For<IEndpointAccessor>();
        accessor.PageEndpointByPaths.Returns(new Dictionary<string, PageEndpoint>
        {
            [derivedPath] = new([derivedEndpoint]),
            [incompatiblePath] = new([incompatibleEndpoint])
        });
        var pageUtils = new PageUtils(Substitute.For<ITempDataProvider>(), viewEngine, accessor,
            new EmptyModelMetadataProvider(), Options.Create(new FormOptions()), provider.GetRequiredService<IServiceScopeFactory>());

        var rendered = await pageUtils.RenderPageAsync<ProbePageModel>(derivedPath, model =>
        {
            model.PageContext.Should().NotBeNull();
            model.ViewData.Should().NotBeNull();
            model.ViewData["Title"] = "Configured Title";
            model.Tag = "configured";
        }, parent);
        rendered.Should().Be("from-di|configured|Configured Title|parent-trace-id");

        Func<Task> renderIncompatible = () => pageUtils.RenderPageAsync<ProbePageModel>(incompatiblePath, _ => { }, parent);
        await renderIncompatible.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage($"*{nameof(UnrelatedPageModel)}*{nameof(ProbePageModel)}*");
    }

    [Fact]
    public async Task Rendering_Should_Throw_InvalidOperationException_For_Missing_View_Missing_Endpoint_Or_Incompatible_Supplied_Model()
    {
        const string derivedPath = "/Pages/DerivedProbe.cshtml";
        const string missingViewPath = "/Pages/MissingView.cshtml";
        const string missingEndpointPath = "/Pages/MissingEndpoint.cshtml";
        var derivedEndpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/DerivedProbe"), 0,
            new EndpointMetadataCollection(new PageActionDescriptor { RelativePath = derivedPath }), "DerivedProbe");
        var services = new ServiceCollection();
        services.AddLogging().AddMvc();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        var derivedPage = new DerivedProbePage { Path = derivedPath };
        var orphanPage = new ProbePage(_ => Task.CompletedTask) { Path = missingEndpointPath };
        var viewEngine = Substitute.For<IRazorViewEngine>();
        using var diagnostics = new DiagnosticListener(nameof(PageUtilsTests));
        viewEngine.GetView(null, derivedPath, true).Returns(ViewEngineResult.Found(derivedPath,
            new RazorView(viewEngine, Substitute.For<IRazorPageActivator>(), [], derivedPage, HtmlEncoder.Default, diagnostics)));
        viewEngine.GetView(null, missingViewPath, true).Returns(ViewEngineResult.NotFound(missingViewPath, []));
        viewEngine.GetView(null, missingEndpointPath, true).Returns(ViewEngineResult.Found(missingEndpointPath,
            new RazorView(viewEngine, Substitute.For<IRazorPageActivator>(), [], orphanPage, HtmlEncoder.Default, diagnostics)));
        var accessor = Substitute.For<IEndpointAccessor>();
        accessor.PageEndpointByPaths.Returns(new Dictionary<string, PageEndpoint> { [derivedPath] = new([derivedEndpoint]) });
        var pageUtils = new PageUtils(Substitute.For<ITempDataProvider>(), viewEngine, accessor,
            new EmptyModelMetadataProvider(), Options.Create(new FormOptions()), provider.GetRequiredService<IServiceScopeFactory>());

        Func<Task> missingView = () => pageUtils.RenderPageAsync(missingViewPath, new ProbePageModel());
        await missingView.Should().ThrowAsync<InvalidOperationException>().WithMessage($"*{missingViewPath}*could not be found*");

        Func<Task> missingEndpoint = () => pageUtils.RenderPageAsync(missingEndpointPath, new ProbePageModel());
        await missingEndpoint.Should().ThrowAsync<InvalidOperationException>().WithMessage($"*{missingEndpointPath}*not registered*");

        Func<Task> incompatibleModel = () => pageUtils.RenderPageAsync(derivedPath, new UnrelatedPageModel());
        await incompatibleModel.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage($"*{nameof(UnrelatedPageModel)}*{nameof(DerivedProbePageModel)}*");
    }

    [Fact]
    public async Task Rendering_With_Supplied_Model_Should_Succeed_When_PageModel_Has_Multiple_Public_Constructors()
    {
        const string multiCtorPath = "/Pages/MultiCtorProbe.cshtml";
        var endpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/MultiCtorProbe"), 0,
            new EndpointMetadataCollection(new PageActionDescriptor { RelativePath = multiCtorPath }), "MultiCtorProbe");
        var services = new ServiceCollection();
        services.AddLogging().AddMvc();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        var page = new MultiCtorProbePage { Path = multiCtorPath };
        var viewEngine = Substitute.For<IRazorViewEngine>();
        using var diagnostics = new DiagnosticListener(nameof(PageUtilsTests));
        viewEngine.GetView(null, multiCtorPath, true).Returns(ViewEngineResult.Found(multiCtorPath,
            new RazorView(viewEngine, Substitute.For<IRazorPageActivator>(), [], page, HtmlEncoder.Default, diagnostics)));
        var accessor = Substitute.For<IEndpointAccessor>();
        accessor.PageEndpointByPaths.Returns(new Dictionary<string, PageEndpoint> { [multiCtorPath] = new([endpoint]) });
        var pageUtils = new PageUtils(Substitute.For<ITempDataProvider>(), viewEngine, accessor,
            new EmptyModelMetadataProvider(), Options.Create(new FormOptions()), provider.GetRequiredService<IServiceScopeFactory>());

        PageUtils.GetDeclaredModelType(page).Should().Be(typeof(MultiCtorProbePageModel));
        var rendered = await pageUtils.RenderPageAsync(multiCtorPath, new MultiCtorProbePageModel("supplied"));
        rendered.Should().Be("supplied");
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Rendering_With_Configure_Should_Dispose_Framework_Created_Sync_And_Async_Models(bool configureThrows)
    {
        const string syncPath = "/Pages/SyncDisposableProbe.cshtml";
        const string asyncPath = "/Pages/AsyncDisposableProbe.cshtml";
        var syncEndpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/SyncDisposableProbe"), 0,
            new EndpointMetadataCollection(new PageActionDescriptor { RelativePath = syncPath }), "SyncDisposableProbe");
        var asyncEndpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/AsyncDisposableProbe"), 0,
            new EndpointMetadataCollection(new PageActionDescriptor { RelativePath = asyncPath }), "AsyncDisposableProbe");
        var services = new ServiceCollection();
        services.AddLogging().AddMvc();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        var syncPage = new SyncDisposableProbePage { Path = syncPath };
        var asyncPage = new AsyncDisposableProbePage { Path = asyncPath };
        var viewEngine = Substitute.For<IRazorViewEngine>();
        using var diagnostics = new DiagnosticListener(nameof(PageUtilsTests));
        viewEngine.GetView(null, syncPath, true).Returns(ViewEngineResult.Found(syncPath,
            new RazorView(viewEngine, Substitute.For<IRazorPageActivator>(), [], syncPage, HtmlEncoder.Default, diagnostics)));
        viewEngine.GetView(null, asyncPath, true).Returns(ViewEngineResult.Found(asyncPath,
            new RazorView(viewEngine, Substitute.For<IRazorPageActivator>(), [], asyncPage, HtmlEncoder.Default, diagnostics)));
        var accessor = Substitute.For<IEndpointAccessor>();
        accessor.PageEndpointByPaths.Returns(new Dictionary<string, PageEndpoint>
        {
            [syncPath] = new([syncEndpoint]),
            [asyncPath] = new([asyncEndpoint])
        });
        var pageUtils = new PageUtils(Substitute.For<ITempDataProvider>(), viewEngine, accessor,
            new EmptyModelMetadataProvider(), Options.Create(new FormOptions()), provider.GetRequiredService<IServiceScopeFactory>());

        var failure = new InvalidOperationException("Configure failed.");
        SyncDisposablePageModel? createdSync = null;
        var syncRender = () => pageUtils.RenderPageAsync<SyncDisposablePageModel>(syncPath, model =>
        {
            createdSync = model;
            if (configureThrows)
                throw failure;
            model.Tag = "sync";
        });

        if (configureThrows)
            (await syncRender.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        else
            (await syncRender()).Should().Be("sync");

        createdSync.Should().NotBeNull();
        createdSync!.DisposeCount.Should().Be(1);

        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AsyncDisposablePageModel? createdAsync = null;
        var asyncTask = pageUtils.RenderPageAsync<AsyncDisposablePageModel>(asyncPath, model =>
        {
            createdAsync = model;
            model.DisposalGate = release.Task;
            if (configureThrows)
                throw failure;
            model.Tag = "async";
        });

        bool completedBeforeCleanup;
        try
        {
            createdAsync.Should().NotBeNull();
            await Task.WhenAny(asyncTask, createdAsync!.DisposalStarted.Task).WaitAsync(TimeSpan.FromSeconds(5));
            completedBeforeCleanup = asyncTask.IsCompleted;
        }
        finally
        {
            release.TrySetResult();
        }

        if (configureThrows)
        {
            Func<Task> awaitAsyncRender = () => asyncTask.WaitAsync(TimeSpan.FromSeconds(5));
            (await awaitAsyncRender.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        }
        else
            (await asyncTask.WaitAsync(TimeSpan.FromSeconds(5))).Should().Be("async");

        completedBeforeCleanup.Should().BeFalse("rendering must await async disposal of framework-created page models");
        createdAsync!.AsyncDisposeCount.Should().Be(1);
        createdAsync.SyncDisposeCount.Should().Be(0);
        createdAsync.Disposed.Should().BeTrue();
    }

    [Theory]
    [DataInlineUnit(false)]
    [DataInlineUnit(true)]
    public async Task Rendering_With_Supplied_Model_Should_Not_Dispose_Caller_Owned_Disposable_Models(bool renderingFails)
    {
        const string syncPath = "/Pages/CallerSyncProbe.cshtml";
        const string asyncPath = "/Pages/CallerAsyncProbe.cshtml";
        var syncEndpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/CallerSyncProbe"), 0,
            new EndpointMetadataCollection(new PageActionDescriptor { RelativePath = syncPath }), "CallerSyncProbe");
        var asyncEndpoint = new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/CallerAsyncProbe"), 0,
            new EndpointMetadataCollection(new PageActionDescriptor { RelativePath = asyncPath }), "CallerAsyncProbe");
        var services = new ServiceCollection();
        services.AddLogging().AddMvc();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        var failure = new InvalidOperationException("Render failed.");
        var syncPage = new ProbePage(razorPage => renderingFails ? Task.FromException(failure) : razorPage.Output.WriteAsync("caller-sync"))
            { Path = syncPath };
        var asyncPage = new ProbePage(razorPage => renderingFails ? Task.FromException(failure) : razorPage.Output.WriteAsync("caller-async"))
            { Path = asyncPath };
        var viewEngine = Substitute.For<IRazorViewEngine>();
        using var diagnostics = new DiagnosticListener(nameof(PageUtilsTests));
        viewEngine.GetView(null, syncPath, true).Returns(ViewEngineResult.Found(syncPath,
            new RazorView(viewEngine, Substitute.For<IRazorPageActivator>(), [], syncPage, HtmlEncoder.Default, diagnostics)));
        viewEngine.GetView(null, asyncPath, true).Returns(ViewEngineResult.Found(asyncPath,
            new RazorView(viewEngine, Substitute.For<IRazorPageActivator>(), [], asyncPage, HtmlEncoder.Default, diagnostics)));
        var accessor = Substitute.For<IEndpointAccessor>();
        accessor.PageEndpointByPaths.Returns(new Dictionary<string, PageEndpoint>
        {
            [syncPath] = new([syncEndpoint]),
            [asyncPath] = new([asyncEndpoint])
        });
        var pageUtils = new PageUtils(Substitute.For<ITempDataProvider>(), viewEngine, accessor,
            new EmptyModelMetadataProvider(), Options.Create(new FormOptions()), provider.GetRequiredService<IServiceScopeFactory>());

        var suppliedSync = new SyncDisposablePageModel();
        var suppliedAsync = new AsyncDisposablePageModel();

        if (renderingFails)
        {
            Func<Task> renderSync = () => pageUtils.RenderPageAsync(syncPath, suppliedSync);
            (await renderSync.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);

            Func<Task> renderAsync = () => pageUtils.RenderPageAsync(asyncPath, suppliedAsync);
            (await renderAsync.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        }
        else
        {
            (await pageUtils.RenderPageAsync(syncPath, suppliedSync)).Should().Be("caller-sync");
            (await pageUtils.RenderPageAsync(asyncPath, suppliedAsync)).Should().Be("caller-async");
        }

        suppliedSync.DisposeCount.Should().Be(0);
        suppliedAsync.AsyncDisposeCount.Should().Be(0);
        suppliedAsync.SyncDisposeCount.Should().Be(0);
        suppliedAsync.Disposed.Should().BeFalse();
    }

    private sealed class ProbePage(Func<ProbePage, Task> render) : Page
    {
        public override Task ExecuteAsync() => render(this);
    }

    private sealed class DerivedProbePage : Page
    {
        public ViewDataDictionary<DerivedProbePageModel> ViewData => (ViewDataDictionary<DerivedProbePageModel>)PageContext.ViewData!;
        public DerivedProbePageModel Model => ViewData.Model;

        public override Task ExecuteAsync() =>
            Output.WriteAsync($"{Model.Dependency.Value}|{Model.Tag}|{ViewData["Title"]}|{ViewContext.HttpContext.TraceIdentifier}");
    }

    private sealed class IncompatibleProbePage : Page
    {
        public ViewDataDictionary<UnrelatedPageModel> ViewData => (ViewDataDictionary<UnrelatedPageModel>)PageContext.ViewData!;
        public UnrelatedPageModel Model => ViewData.Model;
        public override Task ExecuteAsync() => Task.CompletedTask;
    }

    private sealed record ProbeDependency(string Value);

    private class ProbePageModel : PageModel
    {
        public string Tag { get; set; } = string.Empty;
    }

    private sealed class DerivedProbePageModel(ProbeDependency dependency) : ProbePageModel
    {
        public ProbeDependency Dependency { get; } = dependency;
    }

    private sealed class UnrelatedPageModel : PageModel { }

    private sealed class MultiCtorProbePage : Page
    {
        public ViewDataDictionary<MultiCtorProbePageModel> ViewData => (ViewDataDictionary<MultiCtorProbePageModel>)PageContext.ViewData!;
        public MultiCtorProbePageModel Model => ViewData.Model;
        public override Task ExecuteAsync() => Output.WriteAsync(Model.Label);
    }

    private sealed class MultiCtorProbePageModel : PageModel
    {
        public MultiCtorProbePageModel(string label) => Label = label;
        public MultiCtorProbePageModel(ProbeDependency dependency) => Label = dependency.Value;
        public string Label { get; }
    }

    private sealed class ProbeViewStart(string layoutPath) : RazorPage
    {
        public bool Executed { get; private set; }

        public override Task ExecuteAsync()
        {
            Layout = layoutPath;
            Executed = true;
            return Task.CompletedTask;
        }
    }

    private sealed class ProbeLayout : RazorPage
    {
        public override Task ExecuteAsync()
        {
            WriteLiteral("<main>");
            Write(RenderBody());
            WriteLiteral("</main>");
            return Task.CompletedTask;
        }
    }

    private sealed class SyncDisposable : IDisposable
    {
        public int DisposeCount { get; private set; }
        public void Dispose() => DisposeCount++;
    }

    private sealed class AsyncDisposable : IAsyncDisposable
    {
        public TaskCompletionSource DisposalStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task DisposalGate { get; set; } = Task.CompletedTask;
        public int DisposeCount { get; private set; }
        public bool Disposed { get; private set; }

        public async ValueTask DisposeAsync()
        {
            DisposeCount++;
            DisposalStarted.TrySetResult();
            await DisposalGate;
            Disposed = true;
        }
    }

    private sealed class SyncDisposableProbePage : Page
    {
        public ViewDataDictionary<SyncDisposablePageModel> ViewData => (ViewDataDictionary<SyncDisposablePageModel>)PageContext.ViewData!;
        public SyncDisposablePageModel Model => ViewData.Model;
        public override Task ExecuteAsync() => Output.WriteAsync(Model.Tag);
    }

    private sealed class AsyncDisposableProbePage : Page
    {
        public ViewDataDictionary<AsyncDisposablePageModel> ViewData => (ViewDataDictionary<AsyncDisposablePageModel>)PageContext.ViewData!;
        public AsyncDisposablePageModel Model => ViewData.Model;
        public override Task ExecuteAsync() => Output.WriteAsync(Model.Tag);
    }

    private sealed class SyncDisposablePageModel : ProbePageModel, IDisposable
    {
        public int DisposeCount { get; private set; }
        public void Dispose() => DisposeCount++;
    }

    private sealed class AsyncDisposablePageModel : ProbePageModel, IAsyncDisposable, IDisposable
    {
        public TaskCompletionSource DisposalStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task DisposalGate { get; set; } = Task.CompletedTask;
        public int AsyncDisposeCount { get; private set; }
        public int SyncDisposeCount { get; private set; }
        public bool Disposed { get; private set; }

        public async ValueTask DisposeAsync()
        {
            AsyncDisposeCount++;
            DisposalStarted.TrySetResult();
            await DisposalGate;
            Disposed = true;
        }

        public void Dispose() => SyncDisposeCount++;
    }
}
