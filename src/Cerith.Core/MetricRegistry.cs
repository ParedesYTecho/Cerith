#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Cerith.Core;

public sealed class MetricRegistry
{
    private readonly ConcurrentDictionary<MetricId, (MetricDescriptor Descriptor, Func<bool>? Offer)> _descriptors = new();

    public int Count => _descriptors.Count;

    public bool TryRegister(MetricDescriptor descriptor, Func<bool>? offer = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        return _descriptors.TryAdd(descriptor.Id, (descriptor, offer));
    }

    public bool TryGet(MetricId id, out MetricDescriptor? descriptor)
    {
        ArgumentNullException.ThrowIfNull(id);

        var found = _descriptors.TryGetValue(id, out var entry);
        descriptor = entry.Descriptor;
        return found;
    }

    public IReadOnlyCollection<MetricDescriptor> GetSnapshot() =>
        Array.AsReadOnly(_descriptors.Values.Select(entry => entry.Descriptor).ToArray());

    // Decide once per group so the first traffic during a request cannot split an adapter.
    public IReadOnlyCollection<MetricDescriptor> GetPickerSnapshot() =>
        Array.AsReadOnly(_descriptors.Values.GroupBy(entry => entry.Offer)
            .Where(group => group.Key?.Invoke() != false)
            .SelectMany(group => group.Select(entry => entry.Descriptor)).ToArray());
}
