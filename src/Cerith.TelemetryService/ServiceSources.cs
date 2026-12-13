#nullable enable

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Cerith.Core.History;

namespace Cerith.TelemetryService;

internal sealed record ServiceSources(
    Func<HistoryStore> History,
    Func<HardwareTelemetryProvider> Hardware,
    Func<PresentMonTelemetryProvider> Gaming,
    Func<Task> Server,
    IReadOnlyDictionary<string, Func<Task>> Ai);
