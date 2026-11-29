using DRN.Framework.Hosting.Controllers;
using DRN.Framework.Utils.Logging;
using DRN.Framework.Utils.Logging.Diagnostics;

namespace Sample.Hosted.Controllers.Diagnostics;

/// <summary>
/// Receives client-side JavaScript error reports.
/// </summary>
[Route(ControllerRoutes.Diagnostics)]
public class ClientErrorController(IScopedLog scopedLog, IDiagnosticSanitizer sanitizer)
    : ClientErrorControllerBase(scopedLog, sanitizer);
