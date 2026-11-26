using System;
using System.Collections.Generic;
using System.Globalization;
using TFWR.Cli.GameRunTime.Core.Dto;

namespace TFWR.Cli.GameRunTime.Core.Jobs
{
    public static class JobStopReasons
    {
        public const string Error = "error";
        public const string Timeout = "timeout";
        public const string GameTimeout = "game_timeout";
        public const string Requested = "requested";
    }

    /// <summary>
    /// One execution attempt. State, error and timing are written from the main
    /// thread while output is appended from the game thread; every mutation is
    /// guarded by a lock so HTTP snapshots never see a half-updated job.
    /// </summary>
    public sealed class Job
    {
        private readonly object _sync = new object();

        private string _state = JobStates.Running;
        private DateTimeOffset? _endedAt;
        private bool _paused;
        private RuntimeErrorInfo _error;
        private double? _timeoutSeconds;
        private double? _gameTimeoutSeconds;
        private bool _stopOnError;
        private string _stopReason;
        private double? _startedGameTime;
        private double? _endedGameTime;

        internal Job(string id, string file, double speed, DateTimeOffset startedAt)
        {
            Id = id;
            File = file;
            Speed = speed;
            StartedAt = startedAt;
            Output = new OutputRingBuffer();
        }

        public string Id { get; private set; }

        public string File { get; private set; }

        public double Speed { get; private set; }

        public DateTimeOffset StartedAt { get; private set; }

        public OutputRingBuffer Output { get; private set; }

        public string State
        {
            get
            {
                lock (_sync)
                {
                    return _state;
                }
            }
        }

        public bool Paused
        {
            get
            {
                lock (_sync)
                {
                    return _paused;
                }
            }
        }

        public RuntimeErrorInfo Error
        {
            get
            {
                lock (_sync)
                {
                    return _error;
                }
            }
        }

        public DateTimeOffset? EndedAt
        {
            get
            {
                lock (_sync)
                {
                    return _endedAt;
                }
            }
        }

        public double? TimeoutSeconds
        {
            get
            {
                lock (_sync)
                {
                    return _timeoutSeconds;
                }
            }
        }

        public double? GameTimeoutSeconds
        {
            get
            {
                lock (_sync)
                {
                    return _gameTimeoutSeconds;
                }
            }
        }

        public bool StopOnError
        {
            get
            {
                lock (_sync)
                {
                    return _stopOnError;
                }
            }
        }

        public string StopReason
        {
            get
            {
                lock (_sync)
                {
                    return _stopReason;
                }
            }
        }

        public double? StartedGameTime
        {
            get
            {
                lock (_sync)
                {
                    return _startedGameTime;
                }
            }
        }

        public double? EndedGameTime
        {
            get
            {
                lock (_sync)
                {
                    return _endedGameTime;
                }
            }
        }

        public bool IsTerminal
        {
            get { return JobStates.IsTerminal(State); }
        }

        public void Configure(double? timeoutSeconds, bool stopOnError)
        {
            Configure(timeoutSeconds, null, stopOnError, null);
        }

        public void Configure(
            double? timeoutSeconds,
            double? gameTimeoutSeconds,
            bool stopOnError,
            double? startedGameTime)
        {
            lock (_sync)
            {
                _timeoutSeconds = timeoutSeconds;
                _gameTimeoutSeconds = gameTimeoutSeconds;
                _stopOnError = stopOnError;
                _startedGameTime = startedGameTime;
            }
        }

        public void SetEndedGameTime(double? endedGameTime)
        {
            lock (_sync)
            {
                _endedGameTime = endedGameTime;
            }
        }

        public void SetSpeed(double speed)
        {
            lock (_sync)
            {
                Speed = speed;
            }
        }

        public void SetRunning()
        {
            lock (_sync)
            {
                if (JobStates.IsTerminal(_state))
                {
                    return;
                }

                _state = JobStates.Running;
                _paused = false;
            }
        }

        public void SetPaused()
        {
            SetPaused(null);
        }

        public void SetPaused(RuntimeErrorInfo error)
        {
            lock (_sync)
            {
                if (JobStates.IsTerminal(_state))
                {
                    return;
                }

                _state = JobStates.Paused;
                _paused = true;
                if (error != null)
                {
                    _error = error;
                }
            }
        }

        public void SetError(RuntimeErrorInfo error)
        {
            if (error == null)
            {
                return;
            }

            lock (_sync)
            {
                _error = error;
            }
        }

        public void Complete(DateTimeOffset endedAt)
        {
            Finish(JobStates.Completed, endedAt, null, null);
        }

        public void Fail(RuntimeErrorInfo error, DateTimeOffset endedAt)
        {
            Finish(JobStates.Failed, endedAt, error, JobStopReasons.Error);
        }

        public void Stop(DateTimeOffset endedAt, string reason)
        {
            lock (_sync)
            {
                if (JobStates.IsTerminal(_state))
                {
                    return;
                }

                _state = JobStates.Stopped;
                _endedAt = endedAt;
                _paused = false;
                _stopReason = reason;
            }
        }

        private void Finish(
            string state,
            DateTimeOffset endedAt,
            RuntimeErrorInfo error,
            string stopReason)
        {
            lock (_sync)
            {
                if (JobStates.IsTerminal(_state))
                {
                    return;
                }

                _state = state;
                _endedAt = endedAt;
                _paused = false;
                _stopReason = stopReason;
                if (error != null)
                {
                    _error = error;
                }
            }
        }

        public JobData Snapshot()
        {
            lock (_sync)
            {
                return new JobData
                {
                    Id = Id,
                    State = _state,
                    File = File,
                    StartedAt = StartedAt,
                    EndedAt = _endedAt,
                    Speed = Speed,
                    Paused = _paused,
                    Error = _error,
                    OutputCursor = Output.LastSeq,
                    StopReason = _stopReason,
                    TimeoutSeconds = _timeoutSeconds,
                    GameTimeoutSeconds = _gameTimeoutSeconds,
                    StopOnError = _stopOnError,
                    StartedGameTime = _startedGameTime,
                    EndedGameTime = _endedGameTime
                };
            }
        }

        public OutputSlice ReadOutput(long since, int limit)
        {
            return Output.Read(since, limit, JobStates.IsTerminal(State));
        }
    }

    /// <summary>
    /// In-memory job table. Keeps the most recent 20 jobs (newest first) and
    /// generates ids of the form job_yyyyMMddHHmmss_seq.
    /// </summary>
    public sealed class JobTable
    {
        public const int DefaultCapacity = 20;

        private readonly object _sync = new object();
        private readonly List<Job> _jobs = new List<Job>();
        private readonly int _capacity;

        private long _idSeq;

        public JobTable()
            : this(DefaultCapacity)
        {
        }

        public JobTable(int capacity)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException("capacity");
            }

            _capacity = capacity;
        }

        public int Count
        {
            get
            {
                lock (_sync)
                {
                    return _jobs.Count;
                }
            }
        }

        public Job Create(string file, double speed, DateTimeOffset startedAt)
        {
            lock (_sync)
            {
                var id = "job_" +
                         startedAt.LocalDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) +
                         "_" + (++_idSeq).ToString(CultureInfo.InvariantCulture);
                var job = new Job(id, file, speed, startedAt);
                _jobs.Insert(0, job);

                while (_jobs.Count > _capacity)
                {
                    _jobs.RemoveAt(_jobs.Count - 1);
                }

                return job;
            }
        }

        public Job Current
        {
            get
            {
                lock (_sync)
                {
                    return _jobs.Count == 0 ? null : _jobs[0];
                }
            }
        }

        public bool TryGet(string id, out Job job)
        {
            job = null;
            if (string.IsNullOrEmpty(id))
            {
                return false;
            }

            lock (_sync)
            {
                foreach (var candidate in _jobs)
                {
                    if (string.Equals(candidate.Id, id, StringComparison.Ordinal))
                    {
                        job = candidate;
                        return true;
                    }
                }
            }

            return false;
        }

        public IList<JobData> Snapshots()
        {
            var jobs = new List<Job>();
            lock (_sync)
            {
                jobs.AddRange(_jobs);
            }

            var result = new List<JobData>(jobs.Count);
            foreach (var job in jobs)
            {
                result.Add(job.Snapshot());
            }

            return result;
        }
    }
}
