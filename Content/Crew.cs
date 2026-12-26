namespace SE2DecalStudio.Content;

/// <summary>
/// Threads of our own for work on large pictures. The ones that .NET lends are shared with everything else in the game: a picture that takes one second outside of it took seven in there,
/// as long as with a single thread. They wait without costing anything while there is nothing to do.
/// </summary>
internal static class Crew
{
    /// <summary>With the one that asks. The game needs the processor as well.</summary>
    public static readonly int Size = Math.Clamp(Environment.ProcessorCount / 3, 1, 8);

    private sealed class Work(int count, int most, Action<int> action)
    {
        private readonly object _done = new();
        private readonly int _count = count;
        private int _next, _left = count, _in;
        private Exception? _failed;

        /// <summary>Whether another thread can still help.</summary>
        public bool Open => Volatile.Read(ref _next) < _count && Volatile.Read(ref _in) < most;

        public void Help()
        {
            if (Interlocked.Increment(ref _in) <= most)
                for (int i; (i = Interlocked.Increment(ref _next) - 1) < _count;)
                {
                    try
                    {
                        if (Volatile.Read(ref _failed) == null)
                            action(i);
                    }
                    catch (Exception ex) { Interlocked.CompareExchange(ref _failed, ex, null); }
                    if (Interlocked.Decrement(ref _left) == 0)
                        lock (_done)
                            Monitor.PulseAll(_done);
                }
            Interlocked.Decrement(ref _in);
        }

        public void Wait()
        {
            lock (_done)
                while (Volatile.Read(ref _left) > 0)
                    Monitor.Wait(_done);
            if (_failed != null)
                throw new AggregateException(_failed);
        }
    }

    private static readonly List<Work> Waiting = [];
    private static int _started;

    /// <summary>All numbers from 0, side by side. The calling thread works too, so it can also be called from within. Throws if one of them did.</summary>
    /// <param name="most">Threads at once, with the calling one.</param>
    public static void For(int count, Action<int> action, int most = int.MaxValue)
    {
        most = Math.Min(Math.Min(most, Size), count);
        if (most <= 1)
        {
            for (int i = 0; i < count; i++)
                action(i);
            return;
        }
        var work = new Work(count, most, action);
        lock (Waiting)
        {
            for (; _started < Size - 1; _started++)
                new Thread(Serve) { IsBackground = true, Name = $"Decal Studio {_started + 1}" }.Start();
            Waiting.Add(work);
            Monitor.PulseAll(Waiting);
        }
        try { work.Help(); }
        finally
        {
            lock (Waiting)
                Waiting.Remove(work);
        }
        work.Wait();
    }

    /// <summary>On a thread of its own.</summary>
    public static Task<T> Run<T>(Func<T> make) => Task.Factory.StartNew(make, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);

    private static void Serve()
    {
        while (true)
        {
            Work? work;
            lock (Waiting)
                while ((work = Waiting.Find(w => w.Open)) == null)
                    Monitor.Wait(Waiting);
            work.Help();
            // Nothing may stay here while this thread waits: what it worked on can be large.
            work = null;
        }
    }
}
