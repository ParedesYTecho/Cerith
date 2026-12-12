#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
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
    private const double Mebibyte = 1024d * 1024d;
    private const double Gibibyte = 1024d * 1024d * 1024d;
    private const double Gigabyte = 1_000_000_000d;
    private readonly Computer _computer = new()
    {
        IsCpuEnabled = true, IsGpuEnabled = true, IsStorageEnabled = true, IsNetworkEnabled = true
    };
    private readonly Func<IList<IHardware>> _discover;
    private readonly MetricBus _bus;
    private readonly (IHardware Hardware, MetricDescriptor Descriptor, SensorType Type, string? Name)[] _sensors;
    private readonly MetricDescriptor[] _memory;
    private readonly MetricDescriptor _total = new(new MetricId("cpu.total.usage"), "CPU Total Usage", "percentage",
        MetricValueKind.Double, unit: "%");
    public (int Cpu, int Gpu, int Storage, int Network) Discovered { get; private set; }

    public HardwareTelemetryProvider(MetricRegistry registry, MetricBus bus, Func<IList<IHardware>>? discover = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        try
        {
            if (discover is null) _computer.Open();
            _discover = discover ?? (() => _computer.Hardware);
            var bindings = new List<(IHardware, MetricDescriptor, SensorType, string?)>();
            var hardware = _discover();
            var cpus = hardware.Where(h => h.HardwareType == HardwareType.Cpu).ToArray();
            // LHM 0.9.6 indexes system-wide times from zero for each package.
            if (cpus.Length == 1) bindings.Add((cpus[0], _total, SensorType.Load, "CPU Total"));
            else if (!registry.TryRegister(_total))
                throw new InvalidOperationException($"Metric registration failed: {_total.Id}");

            var gpus = hardware
                .Where(h => h.HardwareType is HardwareType.GpuAmd or HardwareType.GpuNvidia or HardwareType.GpuIntel)
                .OrderBy(h => h.Identifier.ToString(), StringComparer.Ordinal)
                .ToArray();
            if (gpus.Select(h => h.Identifier.ToString()).Distinct(StringComparer.Ordinal).Count() != gpus.Length)
                throw new InvalidOperationException("Duplicate GPU identifiers.");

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
                    SensorType.SmallData, "GPU Memory Used");
                Add(gpu, $"{prefix}.vram.total.bytes", $"GPU {index} VRAM Total", "bytes", "B", MetricValueKind.Double,
                    SensorType.SmallData, "GPU Memory Total");
                Add(gpu, $"{prefix}.fan.rpm", $"GPU {index} Fan", "rate", "RPM", MetricValueKind.Double,
                    SensorType.Fan, null);
            }

            var storage = hardware.Where(h => h.HardwareType == HardwareType.Storage)
                .OrderBy(h => h.Identifier.ToString(), StringComparer.Ordinal).ToArray();
            var network = hardware.Where(h => h.HardwareType == HardwareType.Network)
                .OrderBy(h => h.Identifier.ToString(), StringComparer.Ordinal).ToArray();
            Discovered = (cpus.Length, gpus.Length, storage.Length, network.Length);
            if (storage.Select(h => h.Identifier.ToString()).Distinct(StringComparer.Ordinal).Count() != storage.Length ||
                network.Select(h => h.Identifier.ToString()).Distinct(StringComparer.Ordinal).Count() != network.Length)
                throw new InvalidOperationException("Duplicate storage or network identifiers.");

            for (var index = 0; index < storage.Length; index++)
            {
                var disk = storage[index];
                var prefix = $"storage.{index}";
                Add(disk, $"{prefix}.usage", $"Storage {index} Usage", "percentage", "%", MetricValueKind.Double,
                    SensorType.Load, "Used Space");
                Add(disk, $"{prefix}.total.bytes", $"Storage {index} Total", "bytes", "B", MetricValueKind.Double,
                    SensorType.Data, "Total Space");
                Add(disk, $"{prefix}.free.bytes", $"Storage {index} Free", "bytes", "B", MetricValueKind.Double,
                    SensorType.Data, "Free Space");
            }

            for (var index = 0; index < network.Length; index++)
            {
                var nic = network[index];
                var prefix = $"network.{index}";
                Add(nic, $"{prefix}.download.bytes_per_second", $"Network {index} Download", "rate", "B/s", MetricValueKind.Double,
                    SensorType.Throughput, "Download Speed");
                Add(nic, $"{prefix}.upload.bytes_per_second", $"Network {index} Upload", "rate", "B/s", MetricValueKind.Double,
                    SensorType.Throughput, "Upload Speed");
                Add(nic, $"{prefix}.usage", $"Network {index} Usage", "percentage", "%", MetricValueKind.Double,
                    SensorType.Load, "Network Utilization");
            }

            _sensors = bindings.ToArray();
            _memory =
            [
                new(new MetricId("ram.used.bytes"), "RAM Used", "bytes", MetricValueKind.Int64, unit: "B"),
                new(new MetricId("ram.available.bytes"), "RAM Available", "bytes", MetricValueKind.Int64, unit: "B"),
                new(new MetricId("ram.total.bytes"), "RAM Total", "bytes", MetricValueKind.Int64, unit: "B"),
                new(new MetricId("ram.usage"), "RAM Usage", "percentage", MetricValueKind.Double, unit: "%")
            ];
            foreach (var descriptor in _sensors.Select(s => s.Descriptor).Concat(_memory))
                if (!registry.TryRegister(descriptor))
                    throw new InvalidOperationException($"Metric registration failed: {descriptor.Id}");
            void Add(IHardware hardware, string id, string title, string semantic, string unit, MetricValueKind valueKind,
                SensorType type, string? name)
            {
                bindings.Add((hardware, new MetricDescriptor(new MetricId(id), title, semantic, valueKind, unit: unit),
                    type, name));
            }
        }
        catch
        {
            _computer.Close();
            throw;
        }
    }

    public async ValueTask<HardwareDiagnosticSummary> PublishNextAsync(CancellationToken cancellationToken = default)
    {
        var diagnostics = new HardwareDiagnosticSummary();
        if (Discovered.Cpu != 1)
            await Publish(_total.Id, null, MetricState.Unavailable, HardwareSource, null, diagnostics, cancellationToken);
        var present = _discover().ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var group in _sensors.GroupBy(s => s.Hardware))
        {
            string? refreshError = null;
            ISensor[] sensors = [];
            try
            {
                if (present.Contains(group.Key))
                {
                    group.Key.Update();
                    sensors = group.Key.Sensors;
                }
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                refreshError = group.Key.HardwareType switch
                {
                    HardwareType.Cpu => "cpu_refresh_failed",
                    HardwareType.Storage => "storage_refresh_failed",
                    HardwareType.Network => "network_refresh_failed",
                    _ => "gpu_refresh_failed"
                };
            }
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
                        sensors.Any(s => s.SensorType == SensorType.Load && s.Name == "Used Space" && s.Value.HasValue);
                    if (freeSpaceKnown && error is null && match?.Value is float reading)
                    {
                        var positive = binding.Hardware.HardwareType == HardwareType.Storage &&
                            binding.Descriptor.Id.Value.EndsWith(".total.bytes", StringComparison.Ordinal);
                        if (TryNormalize(binding.Hardware.HardwareType, binding.Type, reading, positive, out var normalized))
                        {
                            value = MetricValue.From(normalized);
                            state = MetricState.Fresh;
                        }
                        else error = binding.Type == SensorType.Load ? "invalid_percentage" : "invalid_reading";
                    }
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested) { error = "sensor_read_failed"; }
                if (error is not null) state = MetricState.Error;
                await Publish(binding.Descriptor.Id, value, state, HardwareSource, error, diagnostics, cancellationToken);
            }
        }

        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        var memoryError = GlobalMemoryStatusEx(ref memory) ? null : "memory_read_failed";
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
            await Publish(_memory[index].Id, memoryValues[index], memoryState, MemorySource, memoryError, diagnostics, cancellationToken);
        return diagnostics;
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
        string? errorCode, HardwareDiagnosticSummary diagnostics, CancellationToken cancellationToken)
    {
        var snapshot = new MetricSnapshot(id, value, DateTimeOffset.UtcNow, state,
            value.HasValue ? MetricConfidence.Measured : MetricConfidence.Unknown,
            source: source, errorCode: errorCode);
        await _bus.PublishAsync(snapshot, cancellationToken).ConfigureAwait(false);
        diagnostics.Record(snapshot);
    }

    public void Dispose() => _computer.Close();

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
