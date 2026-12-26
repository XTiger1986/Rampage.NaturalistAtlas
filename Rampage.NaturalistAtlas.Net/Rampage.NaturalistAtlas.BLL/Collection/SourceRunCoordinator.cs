using Rampage.NaturalistAtlas.Model.Enums;
using System.Collections.Concurrent;

namespace Rampage.NaturalistAtlas.Collection
{
    /// <summary>各来源独立串行。已开始的任务按原限流完成，交接时先处理等待中的增量。</summary>
    internal sealed class SourceRunCoordinator
    {
        private sealed class Lease : IDisposable
        {
            private Action? _release;

            public Lease(Action release)
            {
                _release = release;
            }

            public void Dispose()
            {
                Interlocked.Exchange(ref _release, null)?.Invoke();
            }
        }

        private sealed class SourceQueue
        {
            private readonly Queue<TaskCompletionSource<IDisposable>> _increments = new();
            private readonly Queue<TaskCompletionSource<IDisposable>> _background = new();
            private readonly object _gate = new();
            private bool _running;

            public Task<IDisposable> EnterAsync(bool increment)
            {
                lock (_gate)
                {
                    if (!_running)
                    {
                        _running = true;
                        return Task.FromResult<IDisposable>(new Lease(Release));
                    }
                    TaskCompletionSource<IDisposable> waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    (increment ? _increments : _background).Enqueue(waiter);
                    return waiter.Task;
                }
            }

            private void Release()
            {
                lock (_gate)
                {
                    if (_increments.TryDequeue(out var next) || _background.TryDequeue(out next))
                    {
                        next.SetResult(new Lease(Release));
                    }
                    else
                    {
                        _running = false;
                    }
                }
            }
        }

        private readonly ConcurrentDictionary<AtlasSource, SourceQueue> _sources = new();
        private readonly ConcurrentDictionary<string, byte> _active = new();

        internal Task<IDisposable> EnterAsync(AtlasSource source, string task)
        {
            return _sources.GetOrAdd(source, _ => new SourceQueue()).EnterAsync(task == SyncTaskCodes.Increment);
        }

        internal string[] ActiveIds => _active.Keys.ToArray();

        internal IDisposable Track(string logId)
        {
            if (!_active.TryAdd(logId, 0))
            {
                throw new InvalidOperationException("重复的采集日志号");
            }
            return new Lease(() => _active.TryRemove(logId, out _));
        }
    }
}
