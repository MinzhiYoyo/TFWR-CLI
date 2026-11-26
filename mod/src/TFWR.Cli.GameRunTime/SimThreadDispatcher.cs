using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;

namespace TFWR.Cli.GameRunTime
{
    /// <summary>
    /// Executes work on the game's simulation thread. The simulation loop parks
    /// in Monitor.Wait when paused or idle, so Invoke also pulses the game's
    /// lockSimulation object to make the loop run one more iteration and drain
    /// the queue.
    /// </summary>
    public sealed class SimThreadDispatcher
    {
        private readonly ConcurrentQueue<WorkItem> _queue = new ConcurrentQueue<WorkItem>();

        public T Invoke<T>(Func<T> action, int timeoutMs, Action wake)
        {
            if (action == null)
            {
                throw new ArgumentNullException("action");
            }

            var item = new WorkItem(() => action());
            _queue.Enqueue(item);

            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (true)
            {
                if (item.Completion.Task.Wait(25))
                {
                    break;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    item.Cancel();
                    throw new BridgeTimeoutException(
                        "simulation thread did not process the request within " + timeoutMs + " ms");
                }

                if (wake != null)
                {
                    try
                    {
                        wake();
                    }
                    catch
                    {
                        // A failed pulse is not fatal; the next one may succeed.
                    }
                }
            }

            return (T)item.Completion.Task.Result;
        }

        public void Drain(int maxItems)
        {
            for (var i = 0; i < maxItems; i++)
            {
                WorkItem item;
                if (!_queue.TryDequeue(out item))
                {
                    return;
                }

                if (item.IsCancelled)
                {
                    continue;
                }

                item.Execute();
            }
        }

        private sealed class WorkItem
        {
            private readonly Func<object> _action;
            private readonly TaskCompletionSource<object> _completion = new TaskCompletionSource<object>();
            private volatile bool _cancelled;

            public WorkItem(Func<object> action)
            {
                _action = action;
            }

            public TaskCompletionSource<object> Completion
            {
                get { return _completion; }
            }

            public bool IsCancelled
            {
                get { return _cancelled; }
            }

            public void Cancel()
            {
                _cancelled = true;
            }

            public void Execute()
            {
                try
                {
                    _completion.TrySetResult(_action());
                }
                catch (Exception exception)
                {
                    _completion.TrySetException(exception);
                }
            }
        }
    }
}
