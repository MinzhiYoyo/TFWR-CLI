using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;

namespace TFWR.Cli.GameRunTime
{
    public sealed class BridgeTimeoutException : Exception
    {
        public BridgeTimeoutException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// Executes work on Unity's main thread. HTTP requests enqueue work here and
    /// wait for completion; Update drains the queue each frame.
    /// </summary>
    public sealed class MainThreadDispatcher
    {
        private readonly ConcurrentQueue<WorkItem> _queue = new ConcurrentQueue<WorkItem>();

        public T Invoke<T>(Func<T> action, int timeoutMs)
        {
            if (action == null)
            {
                throw new ArgumentNullException("action");
            }

            var item = new WorkItem(() => action());
            _queue.Enqueue(item);

            if (!item.Completion.Task.Wait(timeoutMs))
            {
                throw new BridgeTimeoutException("main thread did not process the request within " + timeoutMs + " ms");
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

                item.Execute();
            }
        }

        private sealed class WorkItem
        {
            private readonly Func<object> _action;
            private readonly TaskCompletionSource<object> _completion = new TaskCompletionSource<object>();

            public WorkItem(Func<object> action)
            {
                _action = action;
            }

            public TaskCompletionSource<object> Completion
            {
                get { return _completion; }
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
