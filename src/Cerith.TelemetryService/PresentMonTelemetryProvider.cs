#nullable enable

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Microsoft.Win32.SafeHandles;

namespace Cerith.TelemetryService;

internal sealed class PresentMonTelemetryProvider : IDisposable
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan IntervalWindow = TimeSpan.FromSeconds(1);
    private readonly MetricBus _bus;
    // Null with an explicit --pid: the target is then fixed for the lifetime of the service.
    private readonly Func<ForegroundSample?>? _readForeground;
    private readonly Func<TimeSpan> _clock;
    private readonly Func<DateTimeOffset> _receiptClock;
    private readonly Func<long> _qpcClock;
    private readonly GameTargetSelector _selector = new();
    private int? _processId;
    private long _createdAt;
    private bool _probation;
    private SafeProcessHandle? _identity;
    private readonly Func<Process, IPresentMonCapture> _openCapture;
    private readonly Func<Process, string?> _readApplicationName;
    private readonly Func<int, Process> _getProcessById;
    internal const string LegacyAverageSuperseded = "display_average_superseded";
    private readonly MetricDescriptor _fps = new(new MetricId("game.fps.display.interval"), "Display interval rate",
        "rate", MetricValueKind.Double,
        description: "1000 divided by the mean sampled positive display-change interval in the observed 1-second window of one swap chain. Not a count of screen updates per wall-clock second.",
        unit: "FPS");
    private readonly MetricDescriptor _frameTime = new(new MetricId("game.frametime.display.interval"), "Display interval mean",
        "duration", MetricValueKind.Double,
        description: "Mean sampled positive display-change interval in the observed 1-second window of one swap chain. Non-displayed rows and unverifiable windows do not contribute.",
        unit: "ms");
    private readonly MetricDescriptor _maximumInterval = new(new MetricId("game.frametime.display.interval.max"), "Longest display interval",
        "duration", MetricValueKind.Double,
        description: "Longest sampled positive display-change interval in the same observed 1-second window as the mean. Overlapping windows can include the same interval. Not a stutter count or a percentile.",
        unit: "ms");
    private readonly MetricDescriptor _legacyFps = new(new MetricId("game.fps.display"), "Legacy Displayed FPS",
        "rate", MetricValueKind.Double, description: "History only. Add Display interval rate in Configure metrics for new measurements.", unit: "FPS");
    private readonly MetricDescriptor _legacyFrameTime = new(new MetricId("game.frametime.display"), "Legacy Displayed Frame Time",
        "duration", MetricValueKind.Double, description: "History only. Add Display interval mean in Configure metrics for new measurements.", unit: "ms");
    private readonly MetricDescriptor _p1 = new(new MetricId("game.fps.display.p01"), "Displayed FPS P1 (10 s)",
        "rate", MetricValueKind.Double,
        description: "PresentMon PM_STAT_PERCENTILE_01 over a requested trailing 10-second window: reciprocal of the linearly interpolated 99th percentile of display-change intervals, including zero-valued samples for non-displayed frames. Warm-up begins with the first positive displayed-change observation and resets after more than two seconds without recent evidence. PresentMon retains at most 4096 frame samples per swap chain, so actual history can be shorter.",
        unit: "FPS");
    private readonly MetricDescriptor _application = new(new MetricId("game.session.application"), "Selected Game",
        "text", MetricValueKind.String);
    private Process? _targetProcess;
    private IPresentMonCapture? _capture;
    private PresentMonReading _lastReading = new(MetricState.Unavailable);
    private MetricState _applicationState = MetricState.Unavailable;
    private string? _applicationName;
    private string? _applicationErrorCode;
    private DateTimeOffset _retryAt;
    private long? _confirmedSessionQpc;
    private bool _targetStopped;
    private bool _targetIdentityFailed;
    private bool _disposed;

    public PresentMonTelemetryProvider(MetricRegistry registry, MetricBus bus, int? processId)
        : this(registry, bus, processId, static process => new PresentMonCapture(process),
            static process => process.ProcessName,
            readForeground: processId is null ? new ForegroundProbe().TryRead : null)
    {
    }

    internal PresentMonTelemetryProvider(MetricRegistry registry, MetricBus bus, int? processId,
        Func<Process, IPresentMonCapture> openCapture, Func<Process, string?>? readApplicationName = null,
        Func<int, Process>? getProcessById = null, Func<ForegroundSample?>? readForeground = null,
        Func<TimeSpan>? clock = null, Func<DateTimeOffset>? receiptClock = null, Func<long>? qpcClock = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _openCapture = openCapture ?? throw new ArgumentNullException(nameof(openCapture));
        _readApplicationName = readApplicationName ?? (static process => process.ProcessName);
        _getProcessById = getProcessById ?? Process.GetProcessById;
        if (processId is <= 0) throw new ArgumentOutOfRangeException(nameof(processId));
        _processId = processId;
        _readForeground = processId is null ? readForeground : null;
        var started = Stopwatch.StartNew();
        _clock = clock ?? (() => started.Elapsed);
        _receiptClock = receiptClock ?? (static () => DateTimeOffset.UtcNow);
        _qpcClock = qpcClock ?? Stopwatch.GetTimestamp;
        if (!registry.TryRegister(_fps) || !registry.TryRegister(_frameTime) || !registry.TryRegister(_p1) ||
            !registry.TryRegister(_maximumInterval) || !registry.TryRegister(_legacyFps) ||
            !registry.TryRegister(_legacyFrameTime) || !registry.TryRegister(_application))
            throw new InvalidOperationException("PresentMon metric registration failed.");
    }

    public async ValueTask PublishNextAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        var foreground = _readForeground?.Invoke();
        if (_readForeground is not null)
            SelectTarget(_selector.Next(foreground, !_targetStopped && !_targetIdentityFailed, _clock()));
        if (_processId is null) StopTarget();
        else if (!_targetStopped && !_targetIdentityFailed) ReadNext(cancellationToken);

        if (_probation)
        {
            // A capture can keep returning frames after Alt-Tab. Never use those to start a session.
            var afterDisplayEvidence = _lastReading.HasRecentDisplayEvidence && foreground?.ProcessId == _processId
                ? _readForeground?.Invoke() : null;
            SelectTarget(_selector.Observe(foreground, afterDisplayEvidence, _clock()));
            if (_processId is null) StopTarget();
        }

        // Open or close the history session before the frame measurements from this same poll.
        var observedAt = _receiptClock();
        var receiptQpc = _qpcClock();
        await PublishApplicationAsync(observedAt, receiptQpc, cancellationToken).ConfigureAwait(false);
        var reading = _probation && !_targetStopped ? new PresentMonReading(MetricState.Unavailable) : _lastReading;
        // A window can end inside the session yet contain an entire pre-session hitch.
        // QPC orders both display endpoints and confirmation; UTC can step between polls.
        if (reading.State == MetricState.Fresh &&
            (reading.IntervalBounds is not { StartQpc: > 0 } bounds || bounds.EndQpc <= bounds.StartQpc ||
             bounds.EndQpc > receiptQpc ||
             (_confirmedSessionQpc is long sessionQpc && bounds.StartQpc < sessionQpc)))
            reading = reading with
            {
                State = MetricState.Unavailable, Fps = null, FrameTimeMilliseconds = null, MaximumIntervalMilliseconds = null,
                ErrorCode = PresentMonIntervalWindow.Unverified, IntervalObservedAt = null, IntervalBounds = null
            };
        var intervalObservedAt = reading.IntervalObservedAt ?? observedAt;
        await PublishAsync(_fps, reading.State, reading.Fps, reading.ErrorCode, intervalObservedAt, cancellationToken, IntervalWindow)
            .ConfigureAwait(false);
        await PublishAsync(_frameTime, reading.State, reading.FrameTimeMilliseconds, reading.ErrorCode,
            intervalObservedAt, cancellationToken, IntervalWindow).ConfigureAwait(false);
        var maximum = NormalizeMetric(reading.State, reading.MaximumIntervalMilliseconds,
            reading.IntervalObservedAt is not null &&
            reading.MaximumIntervalMilliseconds is > 0 and <= PresentMonIntervalWindow.MaxIntervalMilliseconds,
            reading.ErrorCode);
        await PublishAsync(_maximumInterval, maximum.State, maximum.Value, maximum.ErrorCode,
            intervalObservedAt, cancellationToken, IntervalWindow).ConfigureAwait(false);
        await PublishAsync(_p1, reading.P1State, reading.P1Fps, reading.P1ErrorCode, observedAt, cancellationToken)
            .ConfigureAwait(false);
        var legacyState = reading.State == MetricState.Stopped ? MetricState.Stopped : MetricState.Unavailable;
        var legacyCode = legacyState == MetricState.Unavailable && !_probation ? LegacyAverageSuperseded : null;
        await PublishAsync(_legacyFps, legacyState, null, legacyCode, observedAt, cancellationToken).ConfigureAwait(false);
        await PublishAsync(_legacyFrameTime, legacyState, null, legacyCode, observedAt, cancellationToken).ConfigureAwait(false);
    }

    private void SelectTarget(GameTarget target)
    {
        _probation = target.Probation;
        if (target.ProcessId == _processId && target.CreatedAt == _createdAt) return;

        CloseCapture();
        ReleaseProcess();
        _processId = target.ProcessId;
        _createdAt = target.CreatedAt;
        _targetStopped = false;
        _targetIdentityFailed = false;
        _retryAt = default;
        _lastReading = new PresentMonReading(MetricState.Unavailable);
        _applicationState = MetricState.Unavailable;
        _applicationName = null;
        _applicationErrorCode = null;
        _confirmedSessionQpc = null;
    }

    private void ReadNext(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_targetProcess is null && DateTimeOffset.UtcNow < _retryAt) return;
        if (_targetProcess is null && !TryOpenTargetProcess()) return;
        if (!CheckTarget()) return;
        ReadApplicationName();
        if (!CheckTarget()) return;

        if (_capture is null && DateTimeOffset.UtcNow >= _retryAt)
        {
            try { _capture = _openCapture(_targetProcess!); }
            catch (PresentMonCaptureException error) { HandleCaptureFailure(error.State, error.ErrorCode); return; }
            catch (DllNotFoundException) { RecordFailure(MetricState.Error, "presentmon_loader_missing"); return; }
            catch (BadImageFormatException) { RecordFailure(MetricState.Error, "presentmon_architecture"); return; }
            catch (EntryPointNotFoundException) { RecordFailure(MetricState.Error, "presentmon_loader_invalid"); return; }
            catch (Exception) { RecordFailure(MetricState.Error, "presentmon_runtime_failure"); return; }
        }

        if (_capture is null) return;
        var captureFailure = false;
        try
        {
            var reading = Normalize(_capture.Poll());
            if (reading.State == MetricState.Stopped)
            {
                captureFailure = true;
                HandleCaptureFailure(MetricState.Stopped, "target_stopped");
            }
            else
                _lastReading = reading;
        }
        catch (PresentMonCaptureException error)
        {
            captureFailure = true;
            HandleCaptureFailure(error.State, error.ErrorCode);
        }
        catch (DllNotFoundException) { captureFailure = true; RecordFailure(MetricState.Error, "presentmon_loader_missing"); }
        catch (BadImageFormatException) { captureFailure = true; RecordFailure(MetricState.Error, "presentmon_architecture"); }
        catch (EntryPointNotFoundException) { captureFailure = true; RecordFailure(MetricState.Error, "presentmon_loader_invalid"); }
        catch (Exception) { captureFailure = true; RecordFailure(MetricState.Error, "presentmon_runtime_failure"); }

        if (_targetStopped) return;
        if (!CheckTarget()) return;
        if (captureFailure ||
            (_lastReading.State == MetricState.Error &&
             _lastReading.ErrorCode is not ("multiple_swap_chains" or "invalid_reading")))
        {
            CloseCapture();
            _retryAt = DateTimeOffset.UtcNow + RetryDelay;
        }
    }

    private bool TryOpenTargetProcess()
    {
        Process? process = null;
        SafeProcessHandle? identity = null;
        try
        {
            process = _getProcessById(_processId!.Value);
            // Revalidate the selected lifetime on the handle we keep across capture retries.
            identity = GameProcess.OpenTarget(process.Id);
            if (identity.IsInvalid || (_readForeground is not null &&
                (process.Id != _processId || _createdAt <= 0 || GameProcess.CreatedAt(identity) != _createdAt)))
            {
                _targetIdentityFailed = true;
                RecordTargetFailure("target_identity_failed");
                return false;
            }
            _identity = identity;
            identity = null;
            _targetProcess = process;
            process = null;
            return true;
        }
        catch (ArgumentException)
        {
            StopTarget();
            return false;
        }
        catch (Win32Exception)
        {
            _targetIdentityFailed = true;
            RecordTargetFailure("target_identity_failed");
            return false;
        }
        catch (Exception)
        {
            _targetIdentityFailed = true;
            RecordTargetFailure("target_identity_failed");
            return false;
        }
        finally { identity?.Dispose(); process?.Dispose(); }
    }

    private bool CheckTarget()
    {
        try
        {
            if (!_targetProcess!.HasExited) return true;
            StopTarget();
            return false;
        }
        catch (InvalidOperationException)
        {
            StopTarget();
            return false;
        }
        catch (Win32Exception)
        {
            RecordTargetFailure("target_status_failed");
            return false;
        }
    }

    private void ReadApplicationName()
    {
        if (_applicationState == MetricState.Fresh) return;
        try
        {
            var name = _readApplicationName(_targetProcess!);
            if (string.IsNullOrWhiteSpace(name) || name.Contains('/') || name.Contains('\\'))
            {
                _applicationName = null;
                _applicationState = MetricState.Error;
                _applicationErrorCode = "invalid_application_name";
                return;
            }

            _applicationName = name;
            _applicationState = MetricState.Fresh;
            _applicationErrorCode = null;
        }
        catch (Win32Exception)
        {
            _applicationName = null;
            _applicationState = MetricState.Unavailable;
            _applicationErrorCode = null;
        }
        catch (Exception)
        {
            _applicationName = null;
            _applicationState = MetricState.Error;
            _applicationErrorCode = "application_metadata_failure";
        }
    }

    private void HandleCaptureFailure(MetricState state, string errorCode)
    {
        if (state == MetricState.Stopped)
        {
            if (!CheckTarget()) return;
            state = MetricState.Unavailable;
            errorCode = "presentmon_target_unavailable";
        }
        RecordFailure(state, errorCode);
    }

    private void RecordTargetFailure(string errorCode)
    {
        _applicationName = null;
        _applicationState = MetricState.Error;
        _applicationErrorCode = errorCode;
        RecordFailure(MetricState.Error, errorCode);
        CloseCapture();
        _retryAt = DateTimeOffset.UtcNow + RetryDelay;
    }

    private void StopTarget()
    {
        _targetStopped = true;
        _lastReading = new PresentMonReading(MetricState.Stopped, P1State: MetricState.Stopped);
        _applicationName = null;
        _applicationState = MetricState.Stopped;
        _applicationErrorCode = null;
        CloseCapture();
        ReleaseProcess();
    }

    private void ReleaseProcess()
    {
        _targetProcess?.Dispose();
        _targetProcess = null;
        _identity?.Dispose();
        _identity = null;
    }

    private void RecordFailure(MetricState state, string? errorCode)
    {
        var code = state == MetricState.Error ? errorCode ?? "presentmon_api_failure" : null;
        _lastReading = new PresentMonReading(state, ErrorCode: code, P1State: state, P1ErrorCode: code);
        if (state is MetricState.Error or MetricState.Unavailable)
            _retryAt = DateTimeOffset.UtcNow + RetryDelay;
    }

    private static PresentMonReading Normalize(PresentMonReading reading)
    {
        var averages = NormalizeMetric(reading.State, reading.Fps,
            IsFinitePositive(reading.Fps) && IsFinitePositive(reading.FrameTimeMilliseconds), reading.ErrorCode);
        var p1 = NormalizeMetric(reading.P1State, reading.P1Fps,
            IsFinitePositive(reading.P1Fps), reading.P1ErrorCode);
        return new PresentMonReading(averages.State, averages.Value,
            averages.State == MetricState.Fresh ? reading.FrameTimeMilliseconds : null,
            averages.ErrorCode, p1.State, p1.Value, p1.ErrorCode, reading.HasRecentDisplayEvidence,
            averages.State == MetricState.Fresh ? reading.IntervalObservedAt : null,
            averages.State == MetricState.Fresh ? reading.MaximumIntervalMilliseconds : null,
            averages.State == MetricState.Fresh ? reading.IntervalBounds : null);
    }

    private static bool IsFinitePositive(double? value) =>
        value is double number && double.IsFinite(number) && number > 0;

    private static (MetricState State, double? Value, string? ErrorCode) NormalizeMetric(
        MetricState state, double? value, bool validFreshValue, string? errorCode)
    {
        if (state == MetricState.Fresh && !validFreshValue)
        {
            state = MetricState.Error;
            errorCode = "invalid_reading";
        }
        if (state != MetricState.Fresh)
        {
            value = null;
            if (state == MetricState.Error) errorCode ??= "presentmon_api_failure";
            else if (state is not (MetricState.Unavailable or MetricState.Stopped))
            {
                state = MetricState.Error;
                errorCode = "presentmon_invalid_state";
            }
            else if (state != MetricState.Unavailable ||
                errorCode is not (PresentMonIntervalWindow.Unverified or PresentMonIntervalWindow.Unsupported or
                    "multiple_swap_chains")) errorCode = null;
        }
        return (state, value, errorCode);
    }

    private async ValueTask PublishAsync(MetricDescriptor descriptor, MetricState state, double? value,
        string? errorCode, DateTimeOffset observedAt, CancellationToken cancellationToken, TimeSpan? window = null)
    {
        var hasValue = state == MetricState.Fresh && value.HasValue;
        var snapshot = new MetricSnapshot(descriptor.Id,
            hasValue ? MetricValue.From(value!.Value) : null,
            observedAt,
            state,
            hasValue ? MetricConfidence.Measured : MetricConfidence.Unknown,
            source: "PresentMon",
            errorCode: state is MetricState.Error or MetricState.Unavailable ? errorCode : null)
            { WindowDuration = window };
        await _bus.PublishAsync(snapshot, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask PublishApplicationAsync(DateTimeOffset observedAt, long receiptQpc, CancellationToken cancellationToken)
    {
        var state = _probation && !_targetStopped ? MetricState.Unavailable : _applicationState;
        var hasValue = state == MetricState.Fresh && _applicationName is not null;
        _confirmedSessionQpc = hasValue ? _confirmedSessionQpc ?? receiptQpc : null;
        var snapshot = new MetricSnapshot(_application.Id,
            hasValue ? MetricValue.From(_applicationName!) : null,
            observedAt,
            state,
            hasValue ? MetricConfidence.Measured : MetricConfidence.Unknown,
            source: "Windows",
            errorCode: state == MetricState.Error ? _applicationErrorCode : null);
        await _bus.PublishAsync(snapshot, cancellationToken).ConfigureAwait(false);
    }

    private void CloseCapture()
    {
        _capture?.Dispose();
        _capture = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseCapture();
        ReleaseProcess();
    }
}
