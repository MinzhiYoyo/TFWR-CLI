using System;
using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Dto
{
    public sealed class OutputLine
    {
        public long Seq { get; set; }

        public DateTimeOffset Ts { get; set; }

        public string Level { get; set; }

        public string Text { get; set; }

        public bool Truncated { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "seq", Seq },
                { "ts", Ts },
                { "level", Level },
                { "text", Text },
                { "truncated", Truncated }
            };
        }
    }

    public sealed class OutputData
    {
        public string JobId { get; set; }

        public IList<OutputLine> Lines { get; set; }

        public long NextCursor { get; set; }

        public bool Done { get; set; }

        public bool Truncated { get; set; }

        public Dictionary<string, object> ToObject()
        {
            var lines = new List<object>();
            if (Lines != null)
            {
                foreach (var line in Lines)
                {
                    if (line != null)
                    {
                        lines.Add(line.ToObject());
                    }
                }
            }

            return new Dictionary<string, object>
            {
                { "job_id", JobId },
                { "lines", lines },
                { "next_cursor", NextCursor },
                { "done", Done },
                { "truncated", Truncated }
            };
        }
    }

    public sealed class JobData
    {
        public string Id { get; set; }

        public string State { get; set; }

        public string File { get; set; }

        public DateTimeOffset StartedAt { get; set; }

        public DateTimeOffset? EndedAt { get; set; }

        public double Speed { get; set; }

        public bool Paused { get; set; }

        public RuntimeErrorInfo Error { get; set; }

        public long OutputCursor { get; set; }

        public string StopReason { get; set; }

        public double? TimeoutSeconds { get; set; }

        public double? GameTimeoutSeconds { get; set; }

        public bool StopOnError { get; set; }

        public double? StartedGameTime { get; set; }

        public double? EndedGameTime { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "id", Id },
                { "state", State },
                { "file", File },
                { "started_at", StartedAt },
                { "ended_at", EndedAt },
                { "speed", Speed },
                { "paused", Paused },
                { "error", Error == null ? null : Error.ToObject() },
                { "output_cursor", OutputCursor },
                { "stop_reason", StopReason },
                { "timeout_s", TimeoutSeconds },
                { "game_timeout_s", GameTimeoutSeconds },
                { "stop_on_error", StopOnError },
                { "started_game_time", StartedGameTime },
                { "ended_game_time", EndedGameTime }
            };
        }
    }

    public sealed class JobsData
    {
        public IList<JobData> Jobs { get; set; }

        public Dictionary<string, object> ToObject()
        {
            var jobs = new List<object>();
            if (Jobs != null)
            {
                foreach (var job in Jobs)
                {
                    if (job != null)
                    {
                        jobs.Add(job.ToObject());
                    }
                }
            }

            return new Dictionary<string, object> { { "jobs", jobs } };
        }
    }

    /// <summary>
    /// CLI-level run result from documents/api.md section 6.9. The
    /// HTTP /run endpoint returns the simplified {job_id, state} shape from
    /// section 5.7; transaction fields stay null because the plugin never
    /// deploys or restores files.
    /// </summary>
    public sealed class RunResult
    {
        public string JobId { get; set; }

        public string TransactionId { get; set; }

        public string Entry { get; set; }

        public string State { get; set; }

        public IList<OutputLine> OutputTail { get; set; }

        public Dictionary<string, object> ToObject()
        {
            var tail = new List<object>();
            if (OutputTail != null)
            {
                foreach (var line in OutputTail)
                {
                    if (line != null)
                    {
                        tail.Add(line.ToObject());
                    }
                }
            }

            return new Dictionary<string, object>
            {
                { "job_id", JobId },
                { "transaction_id", TransactionId },
                { "entry", Entry },
                { "state", State },
                { "output_tail", tail }
            };
        }
    }

    public sealed class StopResult
    {
        public string JobId { get; set; }

        public string State { get; set; }

        public bool Restored { get; set; }

        public string TransactionId { get; set; }

        public Dictionary<string, object> ToObject()
        {
            return new Dictionary<string, object>
            {
                { "job_id", JobId },
                { "state", State },
                { "restored", Restored },
                { "transaction_id", TransactionId }
            };
        }
    }
}
