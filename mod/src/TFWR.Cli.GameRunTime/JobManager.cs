using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using BepInEx.Logging;
using TFWR.Cli.GameRunTime.Compat;
using TFWR.Cli.GameRunTime.Core;
using TFWR.Cli.GameRunTime.Core.Dto;
using TFWR.Cli.GameRunTime.Core.Jobs;

namespace TFWR.Cli.GameRunTime
{
    public sealed class JobOperationResult
    {
        public Job Job { get; set; }

        public string ErrorCode { get; set; }

        public string ErrorMessage { get; set; }

        public string Hint { get; set; }

        public IList<WarningInfo> Warnings { get; set; }

        public bool Ok
        {
            get { return ErrorCode == null; }
        }
    }

    /// <summary>
    /// Owns the in-memory job table and the single active execution. Run/Stop
    /// and state polling execute on the main thread through EndpointHandlers;
    /// output lines arrive from Logger.OnOutputChanged on the game thread and
    /// are written to a locked per-job ring buffer. HTTP threads only read
    /// snapshots and rings.
    /// </summary>
    public sealed class JobManager
    {
        private const int TickIntervalMs = 100;
        private const int StopWaitMs = 1000;

        private readonly ReflectionFacade _facade;
        private readonly GameStateReader _reader;
        private readonly ManualLogSource _log;
        private readonly JobTable _jobs = new JobTable(JobTable.DefaultCapacity);
        private readonly object _activeLock = new object();
        private readonly OutputFileTailer _fileTailer = new OutputFileTailer();

        private Job _activeJob;
        private object _activeWindow;
        private string _outputFilePath;
        private int _pendingSteps;

        private object _subscribedLogger;
        private Delegate _outputHandler;
        private bool _eventSubscribed;

        private DateTime _nextTickUtc = DateTime.MinValue;
        private bool _gameTimeUnavailableLogged;
        private List<string> _lastPolledLines = new List<string>();

        public JobManager(ReflectionFacade facade, ManualLogSource log)
        {
            if (facade == null)
            {
                throw new ArgumentNullException("facade");
            }

            _facade = facade;
            _reader = new GameStateReader(facade);
            _log = log;
        }

        public IList<JobData> ListJobs()
        {
            return _jobs.Snapshots();
        }

        public JobData GetJob(string id)
        {
            Job job;
            return _jobs.TryGet(id, out job) ? job.Snapshot() : null;
        }

        public JobData GetActiveJob()
        {
            lock (_activeLock)
            {
                return _activeJob == null ? null : _activeJob.Snapshot();
            }
        }

        public void RefreshActiveJob()
        {
            var mainSim = _facade.GetMainSim();
            if (mainSim != null)
            {
                UpdateActiveJob(mainSim, DateTimeOffset.Now);
            }
        }

        public bool SetPaused(bool paused)
        {
            var mainSim = _facade.GetMainSim();
            if (mainSim == null || !_facade.CanPause)
            {
                return false;
            }

            if (!_facade.SetPaused(mainSim, paused))
            {
                return false;
            }

            RefreshActiveJob();
            return true;
        }

        public bool SetSpeed(double value)
        {
            var mainSim = _facade.GetMainSim();
            if (mainSim == null || !_facade.CanSpeed)
            {
                return false;
            }

            if (!_facade.ChangeExecutionSpeed(mainSim, value))
            {
                return false;
            }

            var actual = _facade.GetSpeedFactor(_facade.GetSimulation(mainSim)) ?? value;
            lock (_activeLock)
            {
                if (_activeJob != null)
                {
                    _activeJob.SetSpeed(actual);
                }
            }

            return true;
        }

        public void RequestSteps(int count)
        {
            lock (_activeLock)
            {
                _pendingSteps = Math.Max(0, count);
            }
        }

        public void ClearPendingSteps()
        {
            lock (_activeLock)
            {
                _pendingSteps = 0;
            }
        }

        public OutputData ReadOutput(string id, long since, int limit)
        {
            Job job;
            if (!_jobs.TryGet(id, out job))
            {
                return null;
            }

            var slice = job.ReadOutput(since, limit);
            return new OutputData
            {
                JobId = id,
                Lines = slice.Lines,
                NextCursor = slice.NextCursor,
                Done = slice.Done,
                Truncated = slice.Truncated
            };
        }

        public JobOperationResult Run(RunRequest request)
        {
            var warnings = new List<WarningInfo>();

            var mainSim = _facade.GetMainSim();
            if (mainSim == null || !_facade.IsInGame())
            {
                return Error(
                    "game_not_ready",
                    "The game is not in gameplay. /run is only available after a save has loaded and gameplay has started.",
                    "Load a save, start gameplay, and retry.");
            }

            if (_facade.IsExecuting(mainSim) || _facade.IsSimulating(mainSim))
            {
                return Error(
                    "already_running",
                    "Code is already executing. Stop it before starting another run.",
                    "Use POST /stop, then retry.");
            }

            var workspace = _facade.GetWorkspace(mainSim);
            if (workspace == null)
            {
                return Error("game_not_ready", "The code workspace is not loaded yet.");
            }

            var windowName = Path.GetFileNameWithoutExtension(request.File);
            var actualName = _facade.FindCodeWindowName(workspace, windowName);
            if (actualName == null)
            {
                return Error(
                    "not_found",
                    "No open code window matches " + request.File + ".",
                    "Deploy the file and call POST /refresh before running it.");
            }

            var window = _facade.GetWindow(workspace, actualName);
            if (window == null)
            {
                return Error("not_found", "The code window for " + request.File + " is not available.");
            }

            var saveDir = _facade.GetSaveDir();
            if (!string.IsNullOrEmpty(saveDir) &&
                !File.Exists(Path.Combine(saveDir, request.File)))
            {
                return Error(
                    "not_found",
                    request.File + " does not exist in the active save directory.",
                    "Deploy the file and call POST /refresh before running it.");
            }

            // Finish a job that ended since the last tick before creating a new one.
            UpdateActiveJob(mainSim, DateTimeOffset.Now);

            var startedAt = DateTimeOffset.Now;
            if (request.Speed.HasValue)
            {
                if (_facade.CanSpeed)
                {
                    try
                    {
                        if (!_facade.ChangeExecutionSpeed(mainSim, request.Speed.Value))
                        {
                            warnings.Add(new WarningInfo(
                                "speed_not_applied",
                                "The requested speed could not be applied.",
                                new Dictionary<string, object> { { "requested_speed", request.Speed.Value } }));
                        }
                    }
                    catch (Exception exception)
                    {
                        warnings.Add(new WarningInfo(
                            "speed_not_applied",
                            "The requested speed could not be applied: " + Unwrap(exception).Message,
                            new Dictionary<string, object> { { "requested_speed", request.Speed.Value } }));
                    }
                }
                else
                {
                    warnings.Add(new WarningInfo(
                        "speed_not_applied",
                        "An explicit speed was requested but this game build has no speed binding.",
                        new Dictionary<string, object> { { "requested_speed", request.Speed.Value } }));
                }
            }

            var speed = _facade.GetSpeedFactor(_facade.GetSimulation(mainSim)) ?? 1.0;
            var startedGameTime = _facade.GetCurrentTimeSeconds(mainSim);
            if (request.GameTimeoutSeconds.HasValue && !startedGameTime.HasValue)
            {
                warnings.Add(new WarningInfo(
                    "game_timeout_unavailable",
                    "A game-time budget was requested, but MainSim.GetCurrentTime() is unavailable."));
            }

            var job = _jobs.Create(request.File, speed, startedAt);
            job.Configure(
                request.TimeoutSeconds,
                request.GameTimeoutSeconds,
                request.StopOnError,
                startedGameTime);

            object node;
            try
            {
                node = _facade.ParseCodeWindow(window);
            }
            catch (Exception exception)
            {
                var parseError = new RuntimeErrorInfo
                {
                    Message = Unwrap(exception).Message,
                    Line = null,
                    Column = null,
                    Stack = null
                };
                job.SetEndedGameTime(_facade.GetCurrentTimeSeconds(mainSim));
                job.Fail(parseError, DateTimeOffset.Now);
                return Success(job, warnings);
            }

            if (node == null)
            {
                var parseError = _reader.ReadJobError(mainSim, window) ??
                                 new RuntimeErrorInfo
                                 {
                                     Message = "The code window could not be parsed.",
                                     Line = null,
                                     Column = null,
                                     Stack = null
                                 };
                job.SetEndedGameTime(_facade.GetCurrentTimeSeconds(mainSim));
                job.Fail(parseError, DateTimeOffset.Now);
                return Success(job, warnings);
            }

            if (!EnsureOutputSubscription(mainSim))
            {
                warnings.Add(new WarningInfo(
                    "output_fallback_polling",
                    "Logger.OnOutputChanged is unavailable; output is polled from Logger.GetOutputString() or output.txt."));
            }

            lock (_activeLock)
            {
                _activeJob = job;
                _activeWindow = window;
            }

            _lastPolledLines = new List<string>();
            LoggerLevelPatch.Reset();
            _outputFilePath = OutputFilePath();
            _fileTailer.Reset();

            var logger = _facade.GetLogger(mainSim);
            if (logger != null)
            {
                try
                {
                    _facade.ClearLogger(logger);
                }
                catch (Exception exception)
                {
                    warnings.Add(new WarningInfo(
                        "logger_clear_failed",
                        "Logger.Clear() failed before the run: " + Unwrap(exception).Message));
                }
            }

            try
            {
                _facade.StartMainExecution(mainSim, window, node, false);
            }
            catch (Exception exception)
            {
                var startError = new RuntimeErrorInfo
                {
                    Message = Unwrap(exception).Message,
                    Line = null,
                    Column = null,
                    Stack = null
                };
                job.SetEndedGameTime(_facade.GetCurrentTimeSeconds(mainSim));
                job.Fail(startError, DateTimeOffset.Now);
                ClearActive(job);
                return Success(job, warnings);
            }

            // A very short script can finish inside StartMainExecution.
            if (!_facade.IsExecuting(mainSim) && !_facade.IsPaused(mainSim))
            {
                job.SetEndedGameTime(_facade.GetCurrentTimeSeconds(mainSim));
                job.Complete(DateTimeOffset.Now);
                ClearActive(job);
            }
            else if (_facade.IsPaused(mainSim))
            {
                var error = _reader.ReadJobError(mainSim, window);
                job.SetPaused(error);
            }

            return Success(job, warnings);
        }

        public JobOperationResult Stop(string requestedJobId)
        {
            var mainSim = _facade.GetMainSim();
            if (mainSim == null || !_facade.IsInGame())
            {
                return Error(
                    "game_not_ready",
                    "The game is not in gameplay. /stop is only available after a save has loaded and gameplay has started.");
            }

            Job active;
            lock (_activeLock)
            {
                active = _activeJob;
            }

            Job requested = null;
            if (!string.IsNullOrEmpty(requestedJobId))
            {
                if (!_jobs.TryGet(requestedJobId, out requested))
                {
                    return Error("not_found", "No job matches " + requestedJobId + ".");
                }

                if (active == null || !ReferenceEquals(active, requested))
                {
                    return Error(
                        "not_running",
                        "The requested job is not executing.",
                        "Call GET /jobs/" + requestedJobId + " to inspect its state.");
                }
            }

            var executing = _facade.IsExecuting(mainSim);
            if (!executing)
            {
                if (active != null)
                {
                    active.SetEndedGameTime(_facade.GetCurrentTimeSeconds(mainSim));
                    if (active.Error != null)
                    {
                        active.Fail(active.Error, DateTimeOffset.Now);
                    }
                    else
                    {
                        active.Complete(DateTimeOffset.Now);
                    }

                    ClearActive(active);
                }

                return Error("not_running", "No code is executing.");
            }

            try
            {
                _facade.StopMainExecution(mainSim);
            }
            catch (Exception exception)
            {
                _log.LogError("StopMainExecution failed: " + exception);
                return Error("internal_error", "StopMainExecution failed: " + Unwrap(exception).Message);
            }

            var deadline = DateTime.UtcNow.AddMilliseconds(StopWaitMs);
            while (_facade.IsExecuting(mainSim) && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(10);
            }

            if (_facade.IsExecuting(mainSim))
            {
                return Error(
                    "stop_timeout",
                    "The simulation did not stop within " + StopWaitMs + " ms.",
                    "The game may be inside a long simulation step; retry /stop.");
            }

            if (active != null)
            {
                active.SetEndedGameTime(_facade.GetCurrentTimeSeconds(mainSim));
                active.Stop(DateTimeOffset.Now, JobStopReasons.Requested);
                ClearActive(active);
            }

            return new JobOperationResult
            {
                Job = active,
                Warnings = new List<WarningInfo>()
            };
        }

        /// <summary>
        /// Called from Plugin.Update on the main thread. Throttled to 100 ms so
        /// reflection checks stay cheap while a script runs.
        /// </summary>
        public void Tick()
        {
            var now = DateTime.UtcNow;
            if (now < _nextTickUtc)
            {
                return;
            }

            _nextTickUtc = now.AddMilliseconds(TickIntervalMs);

            Job active;
            lock (_activeLock)
            {
                active = _activeJob;
            }

            if (active == null)
            {
                return;
            }

            var mainSim = _facade.GetMainSim();
            if (mainSim == null)
            {
                return;
            }

            try
            {
                AdvancePendingSteps(mainSim);
                if (!_eventSubscribed)
                {
                    PollLoggerOutput(mainSim, active);
                }

                UpdateActiveJob(mainSim, DateTimeOffset.Now);
            }
            catch (Exception exception)
            {
                _log.LogWarning("Job polling failed: " + exception.Message);
            }
        }

        public void Shutdown()
        {
            UnsubscribeOutput();
            lock (_activeLock)
            {
                _activeJob = null;
                _activeWindow = null;
            }
        }

        private void AdvancePendingSteps(object mainSim)
        {
            int pending;
            lock (_activeLock)
            {
                pending = _pendingSteps;
            }

            if (pending <= 0 || !_facade.IsExecuting(mainSim) || !_facade.IsPaused(mainSim))
            {
                return;
            }

            var stepMode = _facade.GetStepByStepMode(mainSim);
            var advanced = false;
            if (stepMode.HasValue && !stepMode.Value)
            {
                advanced = _facade.SetStepByStepMode(mainSim, true);
            }
            else
            {
                advanced = _facade.NextExecutionStep(mainSim);
            }

            if (!advanced)
            {
                return;
            }

            lock (_activeLock)
            {
                if (_pendingSteps > 0)
                {
                    _pendingSteps--;
                }
            }
        }

        private void UpdateActiveJob(object mainSim, DateTimeOffset now)
        {
            Job active;
            object window;
            lock (_activeLock)
            {
                active = _activeJob;
                window = _activeWindow;
            }

            if (active == null || active.IsTerminal)
            {
                return;
            }

            var executing = _facade.IsExecuting(mainSim);
            var paused = _facade.IsPaused(mainSim);

            if (!executing)
            {
                active.SetEndedGameTime(_facade.GetCurrentTimeSeconds(mainSim));
                if (active.Error != null)
                {
                    active.Fail(active.Error, now);
                }
                else
                {
                    active.Complete(now);
                }

                ClearActive(active);
                return;
            }

            if (paused)
            {
                var error = active.Error;
                if (error == null)
                {
                    error = _reader.ReadJobError(
                        mainSim,
                        window ?? _facade.GetActiveCodeWindow(mainSim));
                }

                active.SetPaused(error);
                if (active.StopOnError && error != null)
                {
                    try
                    {
                        _facade.StopMainExecution(mainSim);
                    }
                    catch (Exception exception)
                    {
                        _log.LogWarning("stop_on_error could not stop the job: " + exception.Message);
                    }

                    active.SetEndedGameTime(_facade.GetCurrentTimeSeconds(mainSim));
                    active.Fail(error, now);
                    ClearActive(active);
                    return;
                }
            }
            else
            {
                active.SetRunning();
            }

            if (GameTimeoutReached(mainSim, active))
            {
                StopJob(mainSim, active, now, JobStopReasons.GameTimeout);
                return;
            }

            var timeout = active.TimeoutSeconds;
            if (!timeout.HasValue || timeout.Value <= 0.0)
            {
                return;
            }

            if ((now - active.StartedAt).TotalSeconds < timeout.Value)
            {
                return;
            }

            StopJob(mainSim, active, now, JobStopReasons.Timeout);
        }

        private bool GameTimeoutReached(object mainSim, Job job)
        {
            var gameTimeout = job.GameTimeoutSeconds;
            var startedGameTime = job.StartedGameTime;
            if (!gameTimeout.HasValue || gameTimeout.Value <= 0.0 || !startedGameTime.HasValue)
            {
                return false;
            }

            var currentGameTime = _facade.GetCurrentTimeSeconds(mainSim);
            if (!currentGameTime.HasValue)
            {
                if (!_gameTimeUnavailableLogged)
                {
                    _gameTimeUnavailableLogged = true;
                    _log.LogWarning(
                        "Game-time timeout is configured, but MainSim.GetCurrentTime() is unavailable.");
                }

                return false;
            }

            return currentGameTime.Value - startedGameTime.Value >= gameTimeout.Value;
        }

        private void StopJob(object mainSim, Job job, DateTimeOffset now, string reason)
        {
            try
            {
                _facade.StopMainExecution(mainSim);
            }
            catch (Exception exception)
            {
                _log.LogWarning(
                    "Job stop (" + reason + ") could not be requested cleanly: " + exception.Message);
            }

            job.SetEndedGameTime(_facade.GetCurrentTimeSeconds(mainSim));
            job.Stop(now, reason);
            ClearActive(job);
        }

        private void ClearActive(Job job)
        {
            lock (_activeLock)
            {
                if (ReferenceEquals(_activeJob, job))
                {
                    _activeJob = null;
                    _activeWindow = null;
                    _pendingSteps = 0;
                }
            }
        }

        private bool EnsureOutputSubscription(object mainSim)
        {
            if (!_facade.CanReadLoggerOutputLine)
            {
                return false;
            }

            var logger = _facade.GetLogger(mainSim);
            if (logger == null)
            {
                return false;
            }

            if (_eventSubscribed && ReferenceEquals(_subscribedLogger, logger))
            {
                return true;
            }

            UnsubscribeOutput();

            var handler = _facade.CreateOutputChangedHandler(OnLoggerOutputChanged);
            if (handler == null || !_facade.AddOutputChanged(logger, handler))
            {
                _eventSubscribed = false;
                return false;
            }

            _subscribedLogger = logger;
            _outputHandler = handler;
            _eventSubscribed = true;
            return true;
        }

        private void UnsubscribeOutput()
        {
            if (_eventSubscribed && _subscribedLogger != null)
            {
                _facade.RemoveOutputChanged(_subscribedLogger, _outputHandler);
            }

            _eventSubscribed = false;
            _subscribedLogger = null;
            _outputHandler = null;
        }

        private void OnLoggerOutputChanged()
        {
            try
            {
                Job job;
                lock (_activeLock)
                {
                    job = _activeJob;
                }

                if (job == null || job.IsTerminal)
                {
                    return;
                }

                var level = LoggerLevelPatch.ConsumeLevel();
                var text = LoggerLevelPatch.ConsumeRawMessage();
                if (string.IsNullOrEmpty(text))
                {
                    text = _facade.GetLastLoggerOutput(_subscribedLogger);
                }

                if (string.IsNullOrEmpty(text))
                {
                    return;
                }

                if (!LoggerLevelPatch.IsInstalled && level == OutputLevels.Print)
                {
                    level = ClassifyLevel(text);
                }

                AppendLines(job, text, level);
            }
            catch (Exception exception)
            {
                // Never let output collection break the game's logging path.
                try
                {
                    _log.LogDebug("Could not append Logger output: " + exception.Message);
                }
                catch
                {
                    // Ignore logging failures.
                }
            }
        }

        private void PollLoggerOutput(object mainSim, Job job)
        {
            var current = _facade.GetLoggerOutput(mainSim);
            if (current == null)
            {
                PollOutputFile(job);
                return;
            }

            var lines = SplitLines(current);
            var overlap = FindOverlap(_lastPolledLines, lines);
            for (var i = overlap; i < lines.Count; i++)
            {
                if (IsSeparator(lines[i]))
                {
                    continue;
                }

                job.Output.Append(DateTimeOffset.Now, ClassifyLevel(lines[i]), _facade.CleanErrorText(lines[i]));
            }

            var start = lines.Count > 100 ? lines.Count - 100 : 0;
            var tail = new List<string>(lines.Count - start);
            for (var i = start; i < lines.Count; i++)
            {
                tail.Add(lines[i]);
            }

            _lastPolledLines = tail;
        }

        private void PollOutputFile(Job job)
        {
            if (string.IsNullOrEmpty(_outputFilePath))
            {
                return;
            }

            var timestamp = DateTimeOffset.Now;
            foreach (var line in _fileTailer.ReadNewLines(_outputFilePath))
            {
                if (line.Length == 0 || IsSeparator(line))
                {
                    continue;
                }

                job.Output.Append(timestamp, ClassifyLevel(line), line);
            }
        }

        private static string OutputFilePath()
        {
            try
            {
                var root = UnityEngine.Application.persistentDataPath;
                return string.IsNullOrEmpty(root) ? null : Path.Combine(root, "output.txt");
            }
            catch
            {
                return null;
            }
        }

        private static List<string> SplitLines(string text)
        {
            var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            var result = new List<string>();
            foreach (var line in normalized.Split('\n'))
            {
                result.Add(line);
            }

            return result;
        }

        private static int FindOverlap(List<string> previous, List<string> current)
        {
            var max = Math.Min(previous.Count, current.Count);
            for (var length = max; length > 0; length--)
            {
                var matches = true;
                for (var i = 0; i < length; i++)
                {
                    if (!string.Equals(
                            previous[previous.Count - length + i],
                            current[i],
                            StringComparison.Ordinal))
                    {
                        matches = false;
                        break;
                    }
                }

                if (matches)
                {
                    return length;
                }
            }

            return 0;
        }

        private void AppendLines(Job job, string text, string level)
        {
            var timestamp = DateTimeOffset.Now;
            var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            foreach (var line in normalized.Split('\n'))
            {
                if (line.Length == 0 || IsSeparator(line))
                {
                    continue;
                }

                job.Output.Append(timestamp, level, _facade.CleanErrorText(line));
            }
        }

        private static bool IsSeparator(string line)
        {
            if (line.Length < 3)
            {
                return false;
            }

            for (var i = 0; i < line.Length; i++)
            {
                if (line[i] != '-')
                {
                    return false;
                }
            }

            return true;
        }

        private static string ClassifyLevel(string text)
        {
            if (text.StartsWith("Error:", StringComparison.Ordinal))
            {
                return OutputLevels.Error;
            }

            if (text.StartsWith("Warning:", StringComparison.Ordinal))
            {
                return OutputLevels.Warning;
            }

            return OutputLevels.Print;
        }

        private static JobOperationResult Success(Job job, List<WarningInfo> warnings)
        {
            return new JobOperationResult
            {
                Job = job,
                Warnings = warnings ?? new List<WarningInfo>()
            };
        }

        private static JobOperationResult Error(string code, string message, string hint = null)
        {
            return new JobOperationResult
            {
                ErrorCode = code,
                ErrorMessage = message,
                Hint = hint
            };
        }

        private static Exception Unwrap(Exception exception)
        {
            var invocation = exception as System.Reflection.TargetInvocationException;
            return invocation != null && invocation.InnerException != null
                ? invocation.InnerException
                : exception;
        }
    }
}
