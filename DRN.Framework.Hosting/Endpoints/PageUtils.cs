using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using NetEscapades.AspNetCore.SecurityHeaders;

namespace DRN.Framework.Hosting.Endpoints;

public interface IPageUtils
{
    Task<string> RenderPageAsync<TModel>(string pagePath, TModel model, HttpContext? parentContext = null) where TModel : PageModel;

    Task<string> RenderPageAsync<TModel>(string pagePath, Action<TModel> configureModel, HttpContext? parentContext = null)
        where TModel : PageModel;
}

[Transient<IPageUtils>]
public class PageUtils(
    ITempDataProvider tempDataProvider,
    IRazorViewEngine viewEngine,
    IEndpointAccessor endpointAccessor,
    IModelMetadataProvider modelMetadataProvider,
    IOptions<FormOptions> formOptions,
    IServiceScopeFactory serviceScopeFactory)
    : IPageUtils
{
    private static readonly ConcurrentDictionary<Type, PageModelMetadata> PageMetadataCache = new();
    private static readonly ConcurrentDictionary<Type, Func<ViewDataDictionary, object, ViewDataDictionary>> ViewDataFactoryCache = new();
    [SuppressMessage("SonarQube", "S3011",
        Justification = "The lookup targets only PageUtils.CreateTypedViewData by name. The Razor model type supplies the generic argument and cannot select a different member.")]
    private static readonly MethodInfo CreateTypedViewDataMethod =
        typeof(PageUtils).GetMethod(nameof(CreateTypedViewData), BindingFlags.Static | BindingFlags.NonPublic)!;

    private sealed record PageModelMetadata(
        Type? DeclaredModelType,
        Func<ViewDataDictionary, object, ViewDataDictionary>? ViewDataFactory);

    public Task<string> RenderPageAsync<TModel>(string pagePath, TModel model, HttpContext? parentContext = null)
        where TModel : PageModel
    {
        ArgumentNullException.ThrowIfNull(model);
        return RenderPageCoreAsync(pagePath, (_, metadata) => ValidateSuppliedModel(pagePath, model, metadata), null, parentContext,
            disposeModel: false);
    }

    public Task<string> RenderPageAsync<TModel>(string pagePath, Action<TModel> configureModel, HttpContext? parentContext = null)
        where TModel : PageModel
    {
        ArgumentNullException.ThrowIfNull(configureModel);
        return RenderPageCoreAsync(pagePath, CreateDeclaredModel<TModel>, configureModel, parentContext, disposeModel: true);
    }

    internal static Type? GetDeclaredModelType(Page razorPage) => GetPageMetadata(razorPage.GetType()).DeclaredModelType;

    private async Task<string> RenderPageCoreAsync<TModel>(
        string pagePath,
        Func<IServiceProvider, PageModelMetadata, TModel> modelFactory,
        Action<TModel>? configureModel,
        HttpContext? parentContext,
        bool disposeModel)
        where TModel : PageModel
    {
        var viewResult = viewEngine.GetView(null, pagePath, true);
        if (viewResult.View == null)
            throw new InvalidOperationException($"The Razor page at '{pagePath}' could not be found.");

        await using var scope = serviceScopeFactory.CreateAsyncScope();
        var context = new DefaultHttpContext();
        context.RequestServices = scope.ServiceProvider;
        context.FormOptions = formOptions.Value;
        context.ServiceScopeFactory = serviceScopeFactory;
        context.Initialize(context.Features);
        if (parentContext != null)
        {
            context.TraceIdentifier = parentContext.TraceIdentifier;
            context.Request.PathBase = parentContext.Request.PathBase;
            context.Items["NETESCAPADES_NONCE"] = parentContext.GetNonce();
        }
        TModel? ownedModel = null;
        try
        {
            var razorView = (RazorView)viewResult.View;
            var razorPage = (Page)razorView.RazorPage;
            if (!endpointAccessor.PageEndpointByPaths.TryGetValue(pagePath, out var pageEndpoint))
                throw new InvalidOperationException($"The Razor page endpoint for '{pagePath}' is not registered in the endpoint catalog.");

            // URL helpers require an endpoint to select endpoint routing for page links.
            context.SetEndpoint(pageEndpoint.PrimaryEndpoint);
            var metadata = GetPageMetadata(razorPage.GetType());
            var declaredModelType = metadata.DeclaredModelType ?? typeof(TModel);
            var model = modelFactory(scope.ServiceProvider, metadata);
            if (disposeModel)
                ownedModel = model;
            var actionContext = new ActionContext(context, context.GetRouteData(), pageEndpoint.ActionDescriptor);
            model.PageContext = new PageContext(actionContext);
            var viewDataModelType = declaredModelType.IsInstanceOfType(model) ? declaredModelType : typeof(TModel);
            var baseViewData = new ViewDataDictionary(modelMetadataProvider, actionContext.ModelState);
            var viewDataFactory = viewDataModelType == metadata.DeclaredModelType && metadata.ViewDataFactory != null
                ? metadata.ViewDataFactory
                : GetViewDataFactory(viewDataModelType);
            model.PageContext.ViewData = viewDataFactory(baseViewData, model);
            razorPage.PageContext = model.PageContext;
            configureModel?.Invoke(model);

            await using var writer = new StringWriter();
            var tempDictionary = new TempDataDictionary(context, tempDataProvider);
            var viewContext = new ViewContext(actionContext, razorView, model.PageContext.ViewData, tempDictionary, writer, new HtmlHelperOptions());
            viewContext.HttpContext = context;

            await razorView.RenderAsync(viewContext);

            return writer.ToString();
        }
        finally
        {
            try
            {
                if (ownedModel is IAsyncDisposable asyncDisposable)
                    await asyncDisposable.DisposeAsync();
                else if (ownedModel is IDisposable disposable)
                    disposable.Dispose();
            }
            finally
            {
                context.Uninitialize();
            }
        }
    }

    private static PageModelMetadata GetPageMetadata(Type pageType) =>
        PageMetadataCache.GetOrAdd(pageType, static type =>
        {
            var modelProperty = type.GetProperty("Model", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                ?? type.GetProperty("Model");
            var declaredModelType = modelProperty?.PropertyType;
            if (declaredModelType == null)
                return new PageModelMetadata(null, null);

            return new PageModelMetadata(declaredModelType, GetViewDataFactory(declaredModelType));
        });

    private static TModel ValidateSuppliedModel<TModel>(string pagePath, TModel model, PageModelMetadata metadata)
        where TModel : PageModel
    {
        if (metadata.DeclaredModelType is { } declared && !declared.IsInstanceOfType(model))
            throw new InvalidOperationException(
                $"The supplied model '{model.GetType().Name}' for '{pagePath}' must be assignable to '{declared.Name}'.");

        return model;
    }

    private static TModel CreateDeclaredModel<TModel>(IServiceProvider services, PageModelMetadata metadata)
        where TModel : PageModel
    {
        var declaredModelType = metadata.DeclaredModelType ?? typeof(TModel);
        if (!typeof(TModel).IsAssignableFrom(declaredModelType))
            throw new InvalidOperationException(
                $"The Razor page model '{declaredModelType.Name}' must derive from '{typeof(TModel).Name}'.");

        return (TModel)ActivatorUtilities.CreateInstance(services, declaredModelType);
    }

    private static Func<ViewDataDictionary, object, ViewDataDictionary> GetViewDataFactory(Type modelType) =>
        ViewDataFactoryCache.GetOrAdd(modelType, static type =>
            CreateTypedViewDataMethod.MakeGenericMethod(type)
                .CreateDelegate<Func<ViewDataDictionary, object, ViewDataDictionary>>());

    private static ViewDataDictionary<TViewModel> CreateTypedViewData<TViewModel>(ViewDataDictionary source, object model) =>
        new(source, model);
}
