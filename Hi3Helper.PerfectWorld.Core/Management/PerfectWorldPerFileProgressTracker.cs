using System;
using System.Collections.Generic;
using Hi3Helper.Plugin.Core;

namespace Hi3Helper.PerfectWorld.Core.Management;

/// <summary>
///     Serializes concurrent multi-file downloads onto Collapse's single per-file progress slot
///     (<see cref="SharedStaticV1Ext.InvokePerFileProgress"/>). Pins one active transfer as the visible focus until
///     it finishes or exits so parallel workers downloading files of different sizes never overwrite each other and
///     cause the inner progress ring to oscillate backwards and forwards.
/// </summary>
public sealed class PerfectWorldPerFileProgressTracker
{
    private const long DefaultThrottleMs = 100;

    private readonly object _sync = new();
    private readonly SortedDictionary<long, (long Done, long Total)> _active = [];
    private readonly Action<long, long> _emitter;
    private readonly Func<long> _clock;
    private readonly long _throttleMs;

    private long _nextId;
    private long? _pinnedId;
    private long _lastEmitTick;

    public PerfectWorldPerFileProgressTracker(
        Action<long, long>? emitter = null,
        Func<long>? clock = null,
        long throttleMs = DefaultThrottleMs)
    {
        _emitter    = emitter ?? InvokeHostPerFileProgress;
        _clock      = clock ?? (() => Environment.TickCount64);
        _throttleMs = Math.Max(0, throttleMs);
    }

    /// <summary>Registers a new in-flight file transfer and returns a scoped handle that releases it on disposal.</summary>
    public TransferScope Begin(long totalBytes)
    {
        if (totalBytes <= 0)
            return default;

        long id;
        lock (_sync)
        {
            id = ++_nextId;
            _active[id] = (0, totalBytes);
            _pinnedId ??= id;
        }

        return new TransferScope(this, id, totalBytes);
    }

    /// <summary>Clears any active tracking state between top-level installer operations.</summary>
    public void Reset()
    {
        lock (_sync)
        {
            _active.Clear();
            _pinnedId = null;
            _lastEmitTick = 0;
        }
    }

    internal void Update(long id, long doneBytes, long totalBytes, bool force)
    {
        if (id <= 0 || totalBytes <= 0) return;

        long clampedDone = Math.Clamp(doneBytes, 0, totalBytes);
        bool shouldEmit = false;

        lock (_sync)
        {
            if (!_active.ContainsKey(id)) return;
            _active[id] = (clampedDone, totalBytes);

            if (_pinnedId != id) return;

            long now = _clock();
            if (!force && _lastEmitTick != 0 && now - _lastEmitTick < _throttleMs)
                return;

            _lastEmitTick = now;
            shouldEmit = true;
        }

        if (shouldEmit)
            EmitSafe(clampedDone, totalBytes);
    }

    internal void End(long id, long totalBytes, bool completed)
    {
        if (id <= 0) return;

        (long Done, long Total)? emitPayload = null;

        lock (_sync)
        {
            bool existed = _active.Remove(id);
            if (_pinnedId != id) return;

            _pinnedId = null;
            long now = _clock();

            if (completed && existed && totalBytes > 0)
            {
                emitPayload = (totalBytes, totalBytes);
                _lastEmitTick = now;
            }

            // Deterministically promote the oldest remaining active transfer so it continues smoothly.
            foreach (KeyValuePair<long, (long Done, long Total)> next in _active)
            {
                _pinnedId = next.Key;
                if (emitPayload == null && next.Value.Total > 0)
                {
                    emitPayload = next.Value;
                    _lastEmitTick = now;
                }
                break;
            }
        }

        if (emitPayload is { } payload)
            EmitSafe(payload.Done, payload.Total);
    }

    private void EmitSafe(long doneBytes, long totalBytes)
    {
        try
        {
            _emitter(Math.Clamp(doneBytes, 0, totalBytes), totalBytes);
        }
        catch
        {
            // Host might not have registered a per-file progress callback (e.g. older builds or unit harnesses).
        }
    }

    private static void InvokeHostPerFileProgress(long doneBytes, long totalBytes) =>
        SharedStaticV1Ext.InvokePerFileProgress(doneBytes, totalBytes);

    /// <summary>RAII scope for a single file transfer registered with <see cref="PerfectWorldPerFileProgressTracker"/>.</summary>
    public struct TransferScope : IDisposable
    {
        private PerfectWorldPerFileProgressTracker? _owner;
        private readonly long _id;
        private readonly long _totalBytes;
        private bool _completed;

        internal TransferScope(PerfectWorldPerFileProgressTracker owner, long id, long totalBytes)
        {
            _owner      = owner;
            _id         = id;
            _totalBytes = totalBytes;
            _completed  = false;
        }

        public void Update(long doneBytes, bool force = false) =>
            _owner?.Update(_id, doneBytes, _totalBytes, force);

        public void MarkCompleted() => _completed = true;

        public void Dispose()
        {
            PerfectWorldPerFileProgressTracker? owner = _owner;
            if (owner == null) return;
            _owner = null;
            owner.End(_id, _totalBytes, _completed);
        }
    }
}
