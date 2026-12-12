#nullable enable

using System;
using System.Security.Cryptography;
using System.Text.Json;
using Cerith.Core;

namespace Cerith.TelemetryService;

// Called inside the provider's state lock, not when a queued observation reaches the writer.
// No link between the random series epoch and the provider's private owner key.
internal sealed class QuotaScope
{
    private long _generation;
    private MetricScope _scope = new();

    internal MetricScope ForGeneration(long generation)
    {
        if (_generation != generation)
        {
            _generation = generation;
            _scope = new();
        }
        return _scope;
    }

    // CLI sources that verify the owner per poll but do not otherwise cache an account generation.
    // Keep only an ephemeral equality tag in memory, never the user or profile fields.
    private readonly object _gate = new();
    private byte[]? _key;
    private byte[]? _last;

    internal MetricScope ForVerifiedOwner(params string?[] fields)
    {
        var encoded = JsonSerializer.SerializeToUtf8Bytes(fields);
        try
        {
            lock (_gate)
            {
                var tag = HMACSHA256.HashData(_key ??= RandomNumberGenerator.GetBytes(32), encoded);
                if (_last is null || !CryptographicOperations.FixedTimeEquals(_last, tag))
                {
                    _last = tag;
                    _scope = new();
                }
                return _scope;
            }
        }
        finally { CryptographicOperations.ZeroMemory(encoded); }
    }
}
