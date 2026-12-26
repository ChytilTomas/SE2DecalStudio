namespace SE2DecalStudio.Content;

/// <summary>
/// Slow work on a background thread where only the newest request counts: one job at a time, and requests or
/// results that a newer request has replaced are dropped. Typing makes a request with every key.
/// </summary>
internal sealed class Latest<TIn, TOut>(Func<TIn, TOut> work) where TIn : class where TOut : class
{
    private readonly object _gate = new();
    private TIn? _next;
    private long _due;
    private int _version;
    private bool _looping, _working;
    private (TIn Input, TOut? Result, Exception? Error)? _done;

    /// <summary>Whether something is still to be done or to be taken.</summary>
    public bool Busy
    {
        get { lock (_gate) return _next != null || _working || _done != null; }
    }

    /// <param name="delay">Milliseconds to wait for a newer request first.</param>
    public void Post(TIn input, int delay = 0)
    {
        lock (_gate)
        {
            (_next, _due, _done, _working) = (input, Environment.TickCount64 + delay, null, false);
            _version++;
            if (_looping)
                return;
            _looping = true;
        }
        Task.Run(Loop);
    }

    public void Cancel()
    {
        lock (_gate)
        {
            (_next, _done, _working) = (null, null, false);
            _version++;
        }
    }

    /// <summary>The finished request, once. Exactly one of result and error is set.</summary>
    public bool TryTake(out TIn input, out TOut? result, out Exception? error)
    {
        lock (_gate)
        {
            (input, result, error) = _done ?? (null!, null, null);
            bool any = _done != null;
            _done = null;
            return any;
        }
    }

    private async Task Loop()
    {
        while (true)
        {
            TIn? input = null;
            int version = 0;
            long wait = 0;
            lock (_gate)
            {
                if (_next == null)
                {
                    _looping = false;
                    return;
                }
                wait = _due - Environment.TickCount64;
                if (wait <= 0)
                    (input, _next, version, _working) = (_next, null, _version, true);
            }
            if (input == null)
            {
                await Task.Delay((int)wait).ConfigureAwait(false);
                continue;
            }
            TOut? result = null;
            Exception? error = null;
            try { result = work(input); }
            catch (Exception ex) { error = ex; }
            lock (_gate)
                if (version == _version)
                    (_done, _working) = ((input, result, error), false);
        }
    }
}
