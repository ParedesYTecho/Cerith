#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using LibreHardwareMonitor.Hardware;

namespace Cerith.TelemetryService;

internal sealed class HardwareTelemetryProvider : IDisposable
{
    private const string HardwareSource = "LibreHardwareMonitor";
    private const string MemorySource = "GlobalMemoryStatusEx";
    private const string VramUsed = "GPU Memory Used";
    private const string VramTotal = "GPU Memory Total";
    private static readonly bool KnownAmdSetter =
        typeof(ISensor).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            == "0.9.6+3d331e3370efb858411f19511373eff65a218701";
    private const double Mebibyte = 1024d * 1024d;
    private const double Gibibyte = 1024d * 1024d * 1024d;
    private const double Gigabyte = 1_000_000_000d;
    private readonly Computer _computer = new()
    {
        IsCpuEnabled = true, IsGpuEnabled = true, IsStorageEnabled = true, IsNetworkEnabled = true
    };
    private readonly Func<IList<IHardware>> _discover;
    private readonly MetricBus _bus;
    private readonly TimeProvider _clock;
    private readonly Func<CpuTimes?> _readCpu;
    private readonly Func<(double? Megahertz, string? Error)>? _readCpuFrequencyLimit;
    private readonly Func<(ulong TotalPhysical, ulong AvailablePhysical)?> _readMemory;
    private readonly Func<(byte Flags, byte Percent)?>? _readBattery;
    private readonly Func<ulong> _readUptimeMs;
    private readonly Func<NetworkInterface[]> _readInterfaces;
    private readonly NetworkCounters[] _network;
    private CpuTimes? _previousCpu;
    private readonly (IHardware Hardware, MetricDescriptor Descriptor, SensorType Type, string? Name)[] _sensors;
    private readonly MetricDescriptor[] _memory;
    private readonly MetricDescriptor _total = new(new MetricId("cpu.total.usage"), "CPU Total Usage", "percentage",
        MetricValueKind.Double, unit: "%");
    private readonly MetricDescriptor _cpuFrequencyLimit = new(new MetricId("cpu.clock.limit.windows.min"),
        "CPU frequency limit reported by Windows", "frequency", MetricValueKind.Double,
        description: "Lowest frequency limit Windows reports across all logical processors in one processor group. Not measured clock speed or a diagnosis of throttling.",
        unit: "MHz");
    private readonly MetricDescriptor _battery = new(new MetricId("system.battery.charge"), "System Battery Charge", "percentage",
        MetricValueKind.Double, description: "Charge remaining as reported by Windows for the system, not an individual battery.", unit: "%");
    private readonly MetricDescriptor _uptime = new(new MetricId("system.uptime.seconds"), "Windows Uptime", "duration",
        MetricValueKind.Int64, description: "Elapsed time since Windows started, including sleep and hibernation.", unit: "s");
    public (int Cpu, int Gpu, int Storage, int Network) Discovered { get; private set; }

    public HardwareTelemetryProvider(MetricRegistry registry, MetricBus bus, Func<IList<IHardware>>? discover = null,
        Func<CpuTimes?>? readCpu = null, Func<NetworkInterface[]>? readInterfaces = null, TimeProvider? clock = null,
        Func<(ulong TotalPhysical, ulong AvailablePhysical)?>? readMemory = null, Func<ulong>? readUptimeMs = null,
        Func<(double? Megahertz, string? Error)>? readCpuFrequencyLimit = null, Func<(byte Flags, byte Percent)?>? readBattery = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _clock = clock ?? TimeProvider.System;
        _readCpu = readCpu ?? CpuTimes.Read;
        _readCpuFrequencyLimit = readCpuFrequencyLimit;
        _readBattery = readBattery;
        _readMemory = readMemory ?? ReadMemory;
        _readUptimeMs = readUptimeMs ?? GetTickCount64;
        _readInterfaces = readInterfaces ?? NetworkInterface.GetAllNetworkInterfaces;
        _discover = discover ?? (() => _computer.Hardware);
        IHardware[] gpus, storage;
        try
        {
            if (discover is null) _computer.Open();
            var hardware = _discover().ToArray();
            gpus = OrderByIdentifier(hardware.Where(h => h.HardwareType is
                HardwareType.GpuAmd or HardwareType.GpuNvidia or HardwareType.GpuIntel));
            storage = OrderByIdentifier(hardware.Where(h => h.HardwareType == HardwareType.Storage));
            _network = OrderByIdentifier(hardware.Where(h => h.HardwareType == HardwareType.Network))
                .Select((nic, index) => new NetworkCounters(nic, index)).ToArray();
            Discovered = (hardware.Count(h => h.HardwareType == HardwareType.Cpu), gpus.Length, storage.Length, _network.Length);
        }
        catch (Exception error)
        {
            CloseComputer();
            if (!RecoverableDiscoveryError(error)) throw;
            // Device indices belong to a complete startup inventory. Never publish a partial
            // list or bind devices that appear later to the indices of an earlier run.
            Console.Error.WriteLine("Hardware: hardware_discovery_failed. Using Windows counters until restart.");
            _discover = static () => [];
            gpus = [];
            storage = [];
            _network = [];
        }

        try
        {
            var bindings = new List<(IHardware, MetricDescriptor, SensorType, string?)>();
            if (!registry.TryRegister(_total))
                throw new InvalidOperationException($"Metric registration failed: {_total.Id}");
            if (_readCpuFrequencyLimit is not null && !registry.TryRegister(_cpuFrequencyLimit))
                throw new InvalidOperationException($"Metric registration failed: {_cpuFrequencyLimit.Id}");

            if (_readBattery is not null && !registry.TryRegister(_battery))
                throw new InvalidOperationException($"Metric registration failed: {_battery.Id}");

            for (var index = 0; index < gpus.Length; index++)
            {
                var gpu = gpus[index];
                var prefix = $"gpu.{index}";
                Add(gpu, $"{prefix}.usage", $"GPU {index} Usage", "percentage", "%", MetricValueKind.Double,
                    SensorType.Load, "GPU Core");
                Add(gpu, $"{prefix}.temperature.core", $"GPU {index} Core Temperature", "temperature", "°C", MetricValueKind.Double,
                    SensorType.Temperature, "GPU Core");
                Add(gpu, $"{prefix}.clock.core", $"GPU {index} Core Clock", "frequency", "MHz", MetricValueKind.Double,
                    SensorType.Clock, "GPU Core");
                Add(gpu, $"{prefix}.vram.used.bytes", $"GPU {index} VRAM Used", "bytes", "B", MetricValueKind.Double,
                    SensorType.SmallData, VramUsed);
                Add(gpu, $"{prefix}.vram.total.bytes", $"GPU {index} VRAM Total", "bytes", "B", MetricValueKind.Double,
                    SensorType.SmallData, VramTotal);
                Add(gpu, $"{prefix}.fan.rpm", $"GPU {index} Fan", "rate", "RPM", MetricValueKind.Double,
                    SensorType.Fan, null);
            }

            for (var index = 0; index < storage.Length; index++)
            {
                var disk = storage[index];
                var prefix = $"storage.{index}";
                // Validate usage before free space, which depends on it in this poll.
                Add(disk, $"{prefix}.usage", $"Storage {index} Usage", "percentage", "%", MetricValueKind.Double,
                    SensorType.Load, "Used Space");
                Add(disk, $"{prefix}.total.bytes", $"Storage {index} Total", "bytes", "B", MetricValueKind.Double,
                    SensorType.Data, "Total Space");
                Add(disk, $"{prefix}.free.bytes", $"Storage {index} Free", "bytes", "B", MetricValueKind.Double,
                    SensorType.Data, "Free Space");
            }

            _sensors = bindings.ToArray();
            _memory =
            [
                new(new MetricId("ram.used.bytes"), "RAM Used", "bytes", MetricValueKind.Int64, unit: "B"),
                new(new MetricId("ram.available.bytes"), "RAM Available", "bytes", MetricValueKind.Int64, unit: "B"),
                new(new MetricId("ram.total.bytes"), "RAM Total", "bytes", MetricValueKind.Int64, unit: "B"),
                new(new MetricId("ram.usage"), "RAM Usage", "percentage", MetricValueKind.Double, unit: "%")
            ];
            foreach (var descriptor in _sensors.Select(s => s.Descriptor).Concat(_memory).Append(_uptime))
                if (!registry.TryRegister(descriptor))
                    throw new InvalidOperationException($"Metric registration failed: {descriptor.Id}");
            foreach (var nic in _network)
            {
                Func<bool> offer = () => nic.HasTraffic;
                foreach (var descriptor in new[] { nic.Download, nic.Upload, nic.Usage })
                    if (!registry.TryRegister(descriptor, offer))
                        throw new InvalidOperationException($"Metric registration failed: {descriptor.Id}");
            }

            void Add(IHardware hardware, string id, string title, string semantic, string unit, MetricValueKind valueKind,
                SensorType type, string? name)
            {
                bindings.Add((hardware, new MetricDescriptor(new MetricId(id), title, semantic, valueKind, unit: unit),
                    type, name));
            }
        }
        catch
        {
            CloseComputer();
            throw;
        }
    }

    private static IHardware[] OrderByIdentifier(IEnumerable<IHardware> devices)
    {
        var ordered = new SortedDictionary<string, IHardware>(StringComparer.Ordinal);
        foreach (var device in devices)
            if (!ordered.TryAdd(device.Identifier.ToString(), device))
                throw new InvalidOperationException("Duplicate hardware identifiers.");
        return [.. ordered.Values];
    }

    public async ValueTask<HardwareDiagnosticSummary> PublishNextAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new HardwareDiagnosticSummary();
        CpuTimes? sample;
        try { sample = _readCpu(); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested) { sample = null; }
        var cpu = CpuTimes.Observe(ref _previousCpu, sample);
        await PublishCounter(_total, cpu.Usage, "GetSystemTimes", cpu.Error, _clock.GetUtcNow());
        if (_readCpuFrequencyLimit is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (double? Megahertz, string? Error) limit;
            try { limit = _readCpuFrequencyLimit(); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                limit = (null, WindowsCpuFrequencyLimit.ReadFailed);
            }
            await PublishCounter(_cpuFrequencyLimit, limit.Error is null ? limit.Megahertz : null,
                "Windows", limit.Error, _clock.GetUtcNow());
        }

        HashSet<IHardware> present;
        string? discoveryError = null;
        try { present = new(_discover(), ReferenceEqualityComparer.Instance); }
        catch (Exception)
        {
            // Discard any partial inventory. Observe(null) also breaks each NIC interval.
            present = [];
            discoveryError = "hardware_rediscovery_failed";
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (_network.Length > 0)
        {
            Dictionary<string, NetworkInterface>? adapters;
            try
            {
                // Enumeration refreshes link status and index; LHM 0.9.6 uses this exact key.
                adapters = discoveryError is null
                    ? _readInterfaces().ToDictionary(n => new Identifier("nic", n.Id).ToString(), StringComparer.Ordinal)
                    : null;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // A failed enumeration invalidates every baseline, not just this poll's output.
                adapters = null;
            }

            foreach (var nic in _network)
            {
                var error = discoveryError ?? (adapters is null ? "network_refresh_failed" : null);
                (double? Download, double? Upload, double? Usage) rates = default;
                try
                {
                    var adapter = present.Contains(nic.Hardware)
                        ? adapters?.GetValueOrDefault(nic.Hardware.Identifier.ToString()) : null;
                    rates = nic.Observe(adapter, _clock);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    error = "network_refresh_failed";
                }
                var at = _clock.GetUtcNow();
                await PublishCounter(nic.Download, rates.Download, "GetIPStatistics", error, at);
                await PublishCounter(nic.Upload, rates.Upload, "GetIPStatistics", error, at);
                await PublishCounter(nic.Usage, rates.Usage, "GetIPStatistics", error, at);
            }
        }
        foreach (var group in _sensors.GroupBy(s => s.Hardware))
        {
            string? refreshError = discoveryError;
            ISensor[] sensors = [];
            AmdUpdates amdUpdates = default;
            try
            {
                if (present.Contains(group.Key))
                {
                    if (group.Key.HardwareType == HardwareType.GpuAmd)
                        amdUpdates = AmdUpdates.Begin(group.Key);
                    group.Key.Update();
                    sensors = group.Key.Sensors;
                }
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                refreshError = group.Key.HardwareType switch
                {
                    HardwareType.Storage => "storage_refresh_failed",
                    _ => "gpu_refresh_failed"
                };
            }
            var observedAt = _clock.GetUtcNow();
            var hasValidUsage = false;
            foreach (var binding in group)
            {
                var state = MetricState.Unavailable;
                MetricValue? value = null;
                string? error = refreshError;
                try
                {
                    ISensor? match = null;
                    foreach (var sensor in sensors)
                    {
                        if (sensor.SensorType != binding.Type || (binding.Name is not null && sensor.Name != binding.Name)) continue;
                        if (match is not null)
                        {
                            error = "ambiguous_sensor";
                            break;
                        }
                        match = sensor;
                    }
                    // LHM 0.9.6 turns missing TotalFreeSize into a Free Space value of zero.
                    var freeSpaceKnown = !binding.Descriptor.Id.Value.EndsWith(".free.bytes", StringComparison.Ordinal) ||
                        hasValidUsage;
                    if (freeSpaceKnown && error is null && match?.Value is float reading)
                    {
                        var positive = binding.Hardware.HardwareType == HardwareType.Storage &&
                            binding.Descriptor.Id.Value.EndsWith(".total.bytes", StringComparison.Ordinal);
                        if (!TryNormalize(binding.Hardware.HardwareType, binding.Type, reading, positive, out var normalized))
                            error = binding.Type == SensorType.Load ? "invalid_percentage" : "invalid_reading";
                        else if (binding.Hardware.HardwareType != HardwareType.GpuAmd ||
                            binding.Name == VramTotal || amdUpdates.WasAssigned(match))
                        {
                            value = MetricValue.From(normalized);
                            state = MetricState.Fresh;
                        }
                    }
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested) { error = "sensor_read_failed"; }
                if (error is not null) state = MetricState.Error;
                if (binding.Type == SensorType.Load && binding.Name == "Used Space")
                    hasValidUsage = state == MetricState.Fresh;
                await Publish(binding.Descriptor.Id, value, state, HardwareSource, error, observedAt, diagnostics, cancellationToken);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        (ulong TotalPhysical, ulong AvailablePhysical)? physical;
        try { physical = _readMemory(); }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            physical = null;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var memory = physical.GetValueOrDefault();
        var memoryError = physical is null ? "memory_read_failed" : null;
        var memoryAt = _clock.GetUtcNow();
        if (memoryError is null && (memory.TotalPhysical == 0 || memory.TotalPhysical > long.MaxValue ||
                                    memory.AvailablePhysical > memory.TotalPhysical))
            memoryError = "invalid_memory";
        var memoryState = memoryError is null ? MetricState.Fresh : MetricState.Error;
        var used = memory.TotalPhysical - memory.AvailablePhysical;
        MetricValue?[] memoryValues = memoryError is null
            ? [MetricValue.From((long)used), MetricValue.From((long)memory.AvailablePhysical),
               MetricValue.From((long)memory.TotalPhysical),
               MetricValue.From(100d * used / memory.TotalPhysical)]
            : [null, null, null, null];
        for (var index = 0; index < _memory.Length; index++)
            await Publish(_memory[index].Id, memoryValues[index], memoryState, MemorySource, memoryError, memoryAt, diagnostics, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        MetricValue? uptime;
        // Divide before converting to Int64 so even the full unsigned counter fits.
        try { uptime = MetricValue.From((long)(_readUptimeMs() / 1000UL)); }
        catch (Exception) { uptime = null; }
        cancellationToken.ThrowIfCancellationRequested();
        // Older v5 writers reject the entire catalog if a new public source literal is persisted.
        await Publish(_uptime.Id, uptime, uptime.HasValue ? MetricState.Fresh : MetricState.Error,
            "Windows", uptime.HasValue ? null : "uptime_read_failed", _clock.GetUtcNow(), diagnostics, cancellationToken);
        if (_readBattery is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (byte Flags, byte Percent)? raw;
            try { raw = _readBattery(); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { raw = null; }
            cancellationToken.ThrowIfCancellationRequested();
            var (percent, error) = WindowsBattery.Project(raw);
            await PublishCounter(_battery, percent, "Windows", error, _clock.GetUtcNow());
        }
        return diagnostics;

        ValueTask PublishCounter(MetricDescriptor descriptor, double? reading, string source, string? error, DateTimeOffset at) =>
            Publish(descriptor.Id, reading is double value ? MetricValue.From(value) : null,
                error is not null ? MetricState.Error : reading.HasValue ? MetricState.Fresh : MetricState.Unavailable,
                source, error, at, diagnostics, cancellationToken);
    }

    // The pinned LHM setter assigns Min on every first finite reading after ResetMin.
    // Overdrive and PMLog can both write the same sensor in one refresh. The last
    // value is authoritative, even when an earlier write set a lower minimum.
    private readonly record struct AmdUpdates(ISensor? Load, ISensor? Temperature, ISensor? Clock,
        ISensor? Fan, ISensor? Vram)
    {
        internal static AmdUpdates Begin(IHardware gpu)
        {
            if (!KnownAmdSetter) return default;
            ISensor[] sensors;
            try { sensors = gpu.Sensors; }
            catch (Exception) { return default; }
            return new(Mark(SensorType.Load, "GPU Core"), Mark(SensorType.Temperature, "GPU Core"),
                Mark(SensorType.Clock, "GPU Core"), Mark(SensorType.Fan, "GPU Fan"), Mark(SensorType.SmallData, VramUsed));

            ISensor? Mark(SensorType type, string name)
            {
                try
                {
                    ISensor? match = null;
                    foreach (var sensor in sensors)
                    {
                        if (sensor.SensorType != type || sensor.Name != name) continue;
                        if (match is not null || sensor.Index != 0 || !ReferenceEquals(sensor.Hardware, gpu) ||
                            sensor.GetType().Assembly != typeof(ISensor).Assembly) return null;
                        match = sensor;
                    }
                    match?.ResetMin();
                    return match?.Min is null ? match : null;
                }
                catch (Exception) { return null; }
            }
        }

        internal bool WasAssigned(ISensor sensor)
        {
            var marked = sensor.SensorType switch
            {
                SensorType.Load => Load,
                SensorType.Temperature => Temperature,
                SensorType.Clock => Clock,
                SensorType.Fan => Fan,
                SensorType.SmallData => Vram,
                _ => null
            };
            return ReferenceEquals(sensor, marked) && sensor.Min.HasValue;
        }
    }

    internal static bool TryNormalize(HardwareType hardwareType, SensorType type, float reading, bool positive, out double value)
    {
        value = 0;
        if (!float.IsFinite(reading) || (type == SensorType.Load ? reading is < 0 or > 100 :
            type != SensorType.Temperature && reading < 0) || (positive && reading <= 0))
            return false;

        var scale = type switch
        {
            SensorType.SmallData => Mebibyte,
            SensorType.Data when hardwareType == HardwareType.Storage => Gigabyte,
            SensorType.Data => Gibibyte,
            _ => 1d
        };
        value = reading * scale;
        return double.IsFinite(value);
    }

    private async ValueTask Publish(MetricId id, MetricValue? value, MetricState state, string source,
        string? errorCode, DateTimeOffset observedAt, HardwareDiagnosticSummary diagnostics, CancellationToken cancellationToken)
    {
        var snapshot = new MetricSnapshot(id, value, observedAt, state,
            value.HasValue ? MetricConfidence.Measured : MetricConfidence.Unknown,
            source: source, errorCode: errorCode);
        await _bus.PublishAsync(snapshot, cancellationToken).ConfigureAwait(false);
        diagnostics.Record(snapshot);
    }

    public void Dispose() => CloseComputer();

    private static bool RecoverableDiscoveryError(Exception error) =>
        error is not (OperationCanceledException or OutOfMemoryException or AccessViolationException);

    private void CloseComputer()
    {
        try { _computer.Close(); }
        catch (Exception error) when (RecoverableDiscoveryError(error))
        {
            Console.Error.WriteLine("Hardware: hardware_close_failed.");
        }
    }

    private static (ulong TotalPhysical, ulong AvailablePhysical)? ReadMemory()
    {
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref memory) ? (memory.TotalPhysical, memory.AvailablePhysical) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    // Keep Windows uptime inclusive of sleep; Environment.TickCount64 changes in .NET 11.
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern ulong GetTickCount64();
}

internal sealed class HardwareDiagnosticSummary
{
    private readonly SortedDictionary<string, int> _errors = new(StringComparer.Ordinal);
    private int _fresh;
    private int _stale;
    private int _unavailable;
    private int _error;

    internal void Record(MetricSnapshot snapshot)
    {
        switch (snapshot.State)
        {
            case MetricState.Fresh: _fresh++; break;
            case MetricState.Stale: _stale++; break;
            case MetricState.Unavailable: _unavailable++; break;
            case MetricState.Error:
                _error++;
                if (snapshot.ErrorCode is { } code)
                    _errors[code] = _errors.GetValueOrDefault(code) + 1;
                break;
            default: throw new InvalidOperationException("Unexpected hardware metric state.");
        }
    }

    public override string ToString() =>
        $"fresh={_fresh} stale={_stale} unavailable={_unavailable} error={_error} codes=" +
        (_errors.Count == 0 ? "none" : string.Join(",", _errors.Select(pair => $"{pair.Key}:{pair.Value}")));
}
