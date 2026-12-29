using System.Diagnostics;
using DRN.Framework.Hosting.Endpoints;
using Microsoft.AspNetCore.Builder;

namespace DRN.Framework.Hosting.DrnProgram;

/// <summary>Elapsed time for one completed stage of application creation.</summary>
public readonly record struct StartupStageTiming(string Stage, TimeSpan Duration);

// Owned by one Development creation. The published snapshot never retains the application or its delegates.
internal sealed class StartupRecorder
{
    private readonly long _started = Stopwatch.GetTimestamp();
    private long _previous;
    private readonly List<StartupStageTiming> _stages = [with(9)];
    private List<string>? _checks;
    private List<Func<RequestDelegate, RequestDelegate>>? _components;
    private List<MiddlewareDetail>? _middleware;

    internal StartupRecorder() => _previous = _started;

    internal TimeSpan CreationDuration => Stopwatch.GetElapsedTime(_started, _previous);
    internal IReadOnlyList<StartupStageTiming> Stages => _stages.AsReadOnly();
    internal IReadOnlyList<string> Checks => _checks == null ? [] : _checks.AsReadOnly();
    internal IEndpointAccessor? ValidatedEndpoints { get; set; }

    internal void Attach(WebApplication app)
    {
        _components = AppBuilderExtensions.GetMiddlewareComponents(app);
        RecordMiddlewareStage("Unattributed");
    }

    internal void CompleteCheck(IDrnStartupCheck check) =>
        (_checks ??= []).Add(check.GetType().FullName ?? check.GetType().Name);

    internal void CompleteStage(string stage)
    {
        var now = Stopwatch.GetTimestamp();
        _stages.Add(new StartupStageTiming(stage, Stopwatch.GetElapsedTime(_previous, now)));
        _previous = now;
        RecordMiddlewareStage(stage);
    }

    internal void RecordMiddlewareStage(string stage, string? lastName = null)
    {
        if (_components is not { Count: > 0 } components) return;
        _middleware ??= [with(components.Capacity)];
        while (_middleware.Count < components.Count)
        {
            var index = _middleware.Count;
            var name = lastName != null && index == components.Count - 1
                ? lastName
                : AppBuilderExtensions.GetMiddlewareName(components[index]);
            _middleware.Add(new MiddlewareDetail(index + 1, name, stage));
        }
    }

    internal IReadOnlyList<MiddlewareDetail>? FinishMiddleware()
    {
        if (_components == null) return null;
        // A failed hook may have added registrations without reaching its stage boundary.
        RecordMiddlewareStage("Unattributed");
        _components = null;
        return _middleware == null ? [] : _middleware.AsReadOnly();
    }
}
