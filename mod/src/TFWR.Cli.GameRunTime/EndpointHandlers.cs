using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using BepInEx.Logging;
using TFWR.Cli.GameRunTime.Compat;
using TFWR.Cli.GameRunTime.Core;
using TFWR.Cli.GameRunTime.Core.Dto;
using TFWR.Cli.GameRunTime.Core.Files;
using TFWR.Cli.GameRunTime.Core.Grid;
using TFWR.Cli.GameRunTime.Core.Http;
using TFWR.Cli.GameRunTime.Core.Items;
using TFWR.Cli.GameRunTime.Core.Jobs;
using TFWR.Cli.GameRunTime.Core.Progress;
using TFWR.Cli.GameRunTime.Core.Rules;
using TFWR.Cli.GameRunTime.Core.State;
using TFWR.Cli.GameRunTime.Core.Unlocks;
using UnityEngine;

namespace TFWR.Cli.GameRunTime
{
    public sealed class EndpointHandlers
    {
        private const int MainThreadTimeoutMs = 5000;
        private const int MaxCodeFileBytes = 1024 * 1024;

        private readonly ReflectionFacade _facade;
        private readonly MainThreadDispatcher _dispatcher;
        private readonly SimThreadDispatcher _simDispatcher;
        private readonly GameStateReader _stateReader;
        private readonly GridReader _gridReader;
        private readonly RulesReader _rulesReader;
        private readonly JobManager _jobs;
        private readonly Func<int> _portProvider;
        private readonly ManualLogSource _log;

        public EndpointHandlers(
            ReflectionFacade facade,
            MainThreadDispatcher dispatcher,
            SimThreadDispatcher simDispatcher,
            JobManager jobs,
            Func<int> portProvider,
            ManualLogSource log)
        {
            if (facade == null)
            {
                throw new ArgumentNullException("facade");
            }

            if (dispatcher == null)
            {
                throw new ArgumentNullException("dispatcher");
            }

            _facade = facade;
            _dispatcher = dispatcher;
            _simDispatcher = simDispatcher;
            _jobs = jobs;
            _stateReader = new GameStateReader(facade);
            _gridReader = new GridReader(facade);
            _rulesReader = new RulesReader(facade);
            _portProvider = portProvider ?? (() => 0);
            _log = log;
        }

        public ApiResponse Ping(RouteRequest request)
        {
            return new ApiResponse(
                HttpStatus.Ok,
                Envelope.Ok(new Dictionary<string, object>
                {
                    { "api_version", PluginInfo.ApiVersion }
                }));
        }

        public ApiResponse Health(RouteRequest request)
        {
            return ExecuteOnMainThread(BuildHealth, "health");
        }

        public ApiResponse State(RouteRequest request)
        {
            if (!_facade.CanState)
            {
                return BusinessError(
                    "unsupported",
                    "The /state endpoint is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            StateGate gate;
            var deadline = DateTime.UtcNow.AddMilliseconds(MainThreadTimeoutMs);
            var gateTimeout = RemainingMilliseconds(deadline);
            if (gateTimeout <= 0)
            {
                return BridgeTimeout("state gate");
            }

            try
            {
                gate = _dispatcher.Invoke(BuildStateGate, gateTimeout);
            }
            catch (BridgeTimeoutException)
            {
                return BridgeTimeout("state gate");
            }
            catch (Exception exception)
            {
                _log.LogError("state gate failed: " + exception);
                return InternalError("Unhandled error while checking game state.");
            }

            if (!gate.InGame)
            {
                return BuildStateResponse(
                    new StateSnapshot
                    {
                        InGame = false,
                        Simulating = false,
                        GameVersion = gate.GameVersion,
                        PluginVersion = PluginInfo.Version,
                        SnapshotAt = DateTimeOffset.Now
                    });
            }

            if (gate.MainSim == null)
            {
                return BuildStateResponse(
                    new StateSnapshot
                    {
                        InGame = false,
                        Simulating = false,
                        GameVersion = gate.GameVersion,
                        PluginVersion = PluginInfo.Version,
                        SnapshotAt = DateTimeOffset.Now
                    },
                    new WarningInfo(
                        "state_not_ready",
                        "The game left gameplay before the state snapshot was taken."));
            }

            StateSnapshot snapshot;
            var snapshotTimeout = RemainingMilliseconds(deadline);
            if (snapshotTimeout <= 0)
            {
                return BridgeTimeout("state snapshot");
            }

            try
            {
                if (_simDispatcher != null && SimulationHook.Dispatcher != null)
                {
                    var mainSim = gate.MainSim;
                    var lockObject = gate.LockObject;
                    snapshot = _simDispatcher.Invoke(
                        () => _stateReader.Capture(mainSim, false),
                        snapshotTimeout,
                        lockObject == null ? (Action)null : () => PulseSimulation(lockObject));
                }
                else
                {
                    var mainSim = gate.MainSim;
                    snapshot = _dispatcher.Invoke(
                        () => _stateReader.Capture(mainSim, true),
                        snapshotTimeout);
                }
            }
            catch (BridgeTimeoutException)
            {
                return BridgeTimeout("state snapshot");
            }
            catch (Exception exception)
            {
                _log.LogError("state snapshot failed: " + exception);
                return InternalError("Unhandled error while reading game state.");
            }

            if (snapshot == null)
            {
                return BridgeTimeout("state snapshot (the simulation thread hook is unavailable while code is executing)");
            }

            snapshot.GameVersion = gate.GameVersion;
            snapshot.PluginVersion = PluginInfo.Version;
            return BuildStateResponse(snapshot);
        }

        private StateGate BuildStateGate()
        {
            var mainSim = _facade.GetMainSim();
            return new StateGate
            {
                InGame = _facade.IsInGame(),
                GameVersion = _facade.GetGameVersion(),
                MainSim = mainSim,
                LockObject = _facade.GetSimulationLock(mainSim)
            };
        }

        public ApiResponse Grid(RouteRequest request)
        {
            var parsed = GridRequestParser.Parse(request == null ? null : request.Query);
            if (!parsed.Ok)
            {
                if (parsed.IsBadRequest)
                {
                    return BadRequest(parsed.ErrorMessage, parsed.Hint);
                }

                return BusinessError(parsed.ErrorCode, parsed.ErrorMessage, parsed.Hint);
            }

            if (!_facade.CanGrid)
            {
                return BusinessError(
                    "unsupported",
                    "The /grid endpoint is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            StateGate gate;
            var deadline = DateTime.UtcNow.AddMilliseconds(MainThreadTimeoutMs);
            var gateTimeout = RemainingMilliseconds(deadline);
            if (gateTimeout <= 0)
            {
                return BridgeTimeout("grid gate");
            }

            try
            {
                gate = _dispatcher.Invoke(BuildStateGate, gateTimeout);
            }
            catch (BridgeTimeoutException)
            {
                return BridgeTimeout("grid gate");
            }
            catch (Exception exception)
            {
                _log.LogError("grid gate failed: " + exception);
                return InternalError("Unhandled error while checking game state.");
            }

            if (!gate.InGame || gate.MainSim == null)
            {
                return BusinessError(
                    "game_not_ready",
                    "The game is not in a loaded save. /grid is only available after gameplay has started.",
                    "Load a save, start gameplay, and retry.");
            }

            GridReadResult result;
            var readTimeout = RemainingMilliseconds(deadline);
            if (readTimeout <= 0)
            {
                return BridgeTimeout("grid snapshot");
            }

            try
            {
                if (_simDispatcher != null && SimulationHook.Dispatcher != null)
                {
                    var mainSim = gate.MainSim;
                    var lockObject = gate.LockObject;
                    result = _simDispatcher.Invoke(
                        () => _gridReader.Capture(mainSim, parsed.Request, false),
                        readTimeout,
                        lockObject == null ? (Action)null : () => PulseSimulation(lockObject));
                }
                else
                {
                    var mainSim = gate.MainSim;
                    result = _dispatcher.Invoke(
                        () => _gridReader.Capture(mainSim, parsed.Request, true),
                        readTimeout);
                }
            }
            catch (BridgeTimeoutException)
            {
                return BridgeTimeout("grid snapshot");
            }
            catch (Exception exception)
            {
                _log.LogError("grid snapshot failed: " + exception);
                return InternalError("Unhandled error while reading the farm grid.");
            }

            if (result == null)
            {
                return BridgeTimeout(
                    "grid snapshot (the simulation thread hook is unavailable while code is executing)");
            }

            if (!result.Ok)
            {
                return BusinessError(result.ErrorCode, result.ErrorMessage, result.Hint);
            }

            var warnings = new List<WarningInfo>(_facade.Warnings);
            foreach (var warning in result.Warnings)
            {
                if (warning != null)
                {
                    AddWarning(warnings, warning.Code, warning.Message, warning.Details);
                }
            }

            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(result.Data.ToObject(), warnings));
        }

        public ApiResponse Progress(RouteRequest request)
        {
            var parsed = ProgressRequestParser.Parse(request == null ? null : request.Query);
            if (!parsed.Ok)
            {
                return BadRequest(parsed.ErrorMessage, parsed.Hint);
            }

            if (!_facade.CanProgress)
            {
                return BusinessError(
                    "unsupported",
                    "The /progress endpoint is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            StateGate gate;
            var deadline = DateTime.UtcNow.AddMilliseconds(MainThreadTimeoutMs);
            var gateTimeout = RemainingMilliseconds(deadline);
            if (gateTimeout <= 0)
            {
                return BridgeTimeout("progress gate");
            }

            try
            {
                gate = _dispatcher.Invoke(BuildStateGate, gateTimeout);
            }
            catch (BridgeTimeoutException)
            {
                return BridgeTimeout("progress gate");
            }
            catch (Exception exception)
            {
                _log.LogError("progress gate failed: " + exception);
                return InternalError("Unhandled error while checking game state.");
            }

            if (!gate.InGame || gate.MainSim == null)
            {
                return BusinessError(
                    "game_not_ready",
                    "The game is not in a loaded save. /progress is only available after gameplay has started.",
                    "Load a save, start gameplay, and retry.");
            }

            ProgressCapture result;
            var readTimeout = RemainingMilliseconds(deadline);
            if (readTimeout <= 0)
            {
                return BridgeTimeout("progress snapshot");
            }

            try
            {
                if (_simDispatcher != null && SimulationHook.Dispatcher != null)
                {
                    var mainSim = gate.MainSim;
                    var lockObject = gate.LockObject;
                    result = _simDispatcher.Invoke(
                        () => CaptureProgress(mainSim, parsed.Request.IncludeLocked, false),
                        readTimeout,
                        lockObject == null ? (Action)null : () => PulseSimulation(lockObject));
                }
                else
                {
                    var mainSim = gate.MainSim;
                    result = _dispatcher.Invoke(
                        () => CaptureProgress(mainSim, parsed.Request.IncludeLocked, true),
                        readTimeout);
                }
            }
            catch (BridgeTimeoutException)
            {
                return BridgeTimeout("progress snapshot");
            }
            catch (Exception exception)
            {
                _log.LogError("progress snapshot failed: " + exception);
                return InternalError("Unhandled error while reading tech tree progress.");
            }

            if (result == null)
            {
                return BridgeTimeout(
                    "progress snapshot (the simulation thread hook is unavailable while code is executing)");
            }

            if (!result.Ok)
            {
                return BusinessError(result.ErrorCode, result.ErrorMessage, result.Hint);
            }

            var warnings = new List<WarningInfo>(_facade.Warnings);
            foreach (var warning in result.Warnings)
            {
                if (warning != null)
                {
                    AddWarning(warnings, warning.Code, warning.Message, warning.Details);
                }
            }

            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(result.Data.ToObject(), warnings));
        }

        public ApiResponse Rules(RouteRequest request)
        {
            var parsed = RulesRequestParser.Parse(request == null ? null : request.Query);
            if (!parsed.Ok)
            {
                return BadRequest(parsed.ErrorMessage, parsed.Hint);
            }

            if (!_facade.CanRules)
            {
                return BusinessError(
                    "unsupported",
                    "The /rules endpoint is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            StateGate gate;
            var deadline = DateTime.UtcNow.AddMilliseconds(MainThreadTimeoutMs);
            var gateTimeout = RemainingMilliseconds(deadline);
            if (gateTimeout <= 0)
            {
                return BridgeTimeout("rules gate");
            }

            try
            {
                gate = _dispatcher.Invoke(BuildStateGate, gateTimeout);
            }
            catch (BridgeTimeoutException)
            {
                return BridgeTimeout("rules gate");
            }
            catch (Exception exception)
            {
                _log.LogError("rules gate failed: " + exception);
                return InternalError("Unhandled error while checking game state.");
            }

            if (!gate.InGame || gate.MainSim == null)
            {
                return BusinessError(
                    "game_not_ready",
                    "The game is not in a loaded save. /rules is only available after gameplay has started.",
                    "Load a save, start gameplay, and retry.");
            }

            RulesReadResult result;
            var readTimeout = RemainingMilliseconds(deadline);
            if (readTimeout <= 0)
            {
                return BridgeTimeout("rules snapshot");
            }

            try
            {
                var mainSim = gate.MainSim;
                result = _dispatcher.Invoke(
                    () => _rulesReader.Capture(mainSim, parsed.Request),
                    readTimeout);
            }
            catch (BridgeTimeoutException)
            {
                return BridgeTimeout("rules snapshot");
            }
            catch (Exception exception)
            {
                _log.LogError("rules snapshot failed: " + exception);
                return InternalError("Unhandled error while reading game rules.");
            }

            if (result == null)
            {
                return BridgeTimeout("rules snapshot");
            }

            if (!result.Ok)
            {
                return BusinessError(result.ErrorCode, result.ErrorMessage, result.Hint);
            }

            var warnings = new List<WarningInfo>(_facade.Warnings);
            foreach (var warning in result.Warnings)
            {
                if (warning != null)
                {
                    AddWarning(warnings, warning.Code, warning.Message, warning.Details);
                }
            }

            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(result.Data.ToObject(), warnings));
        }

        private ApiResponse BuildStateResponse(StateSnapshot snapshot, params WarningInfo[] extraWarnings)
        {
            var result = StateMapper.Build(snapshot);
            var warnings = new List<WarningInfo>(_facade.Warnings);
            if (extraWarnings != null)
            {
                foreach (var warning in extraWarnings)
                {
                    if (warning != null)
                    {
                        AddWarning(warnings, warning.Code, warning.Message, warning.Details);
                    }
                }
            }

            foreach (var warning in result.Warnings)
            {
                AddWarning(warnings, warning.Code, warning.Message, warning.Details);
            }

            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(result.Data.ToObject(), warnings));
        }

        private static void PulseSimulation(object lockObject)
        {
            if (lockObject == null)
            {
                return;
            }

            if (!System.Threading.Monitor.TryEnter(lockObject, 50))
            {
                return;
            }

            try
            {
                System.Threading.Monitor.PulseAll(lockObject);
            }
            finally
            {
                System.Threading.Monitor.Exit(lockObject);
            }
        }

        public ApiResponse Files(RouteRequest request)
        {
            if (!_facade.CanUseFiles)
            {
                return BusinessError(
                    "unsupported",
                    "The /files endpoint is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            return ExecuteOnMainThread(BuildFiles, "files");
        }

        public ApiResponse FilesContent(RouteRequest request)
        {
            string live;
            if (request == null ||
                !request.Query.TryGetValue("live", out live) ||
                !string.Equals(live, "true", StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest(
                    "GET /files/{name} only returns the in-memory code window version. Add live=true.",
                    "Use the CLI's files read --deployed to read the deployed .py file directly from disk.");
            }

            var name = ReadPathParameter(request, "name");
            if (!CodeFileName.IsValidPyFileName(name))
            {
                return BadRequest(
                    "The file name must be a top-level .py file name without path separators, '..', or Windows reserved names.");
            }

            if (!_facade.CanReadLiveFile)
            {
                return BusinessError(
                    "unsupported",
                    "Live code window reads are not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            return ExecuteOnMainThread(() => BuildFileContent(name), "files live");
        }

        public ApiResponse Refresh(RouteRequest request)
        {
            if (!string.IsNullOrWhiteSpace(request.Body))
            {
                try
                {
                    var body = JsonCodec.Parse(request.Body);
                    if (!(body is IDictionary<string, object>))
                    {
                        return BadRequest("The /refresh request body must be a JSON object.");
                    }
                }
                catch (JsonCodecException exception)
                {
                    return BadRequest("The /refresh request body is not valid JSON: " + exception.Message);
                }
            }

            if (!_facade.CanRefresh)
            {
                return BusinessError(
                    "unsupported",
                    "The /refresh endpoint is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            return ExecuteOnMainThread(DoRefresh, "refresh");
        }

        public ApiResponse Run(RouteRequest request)
        {
            RunRequest runRequest;
            string parseError;
            if (!RunRequestParser.TryParse(request.Body, out runRequest, out parseError))
            {
                return BadRequest(parseError);
            }

            if (!_facade.CanRun)
            {
                return BusinessError(
                    "unsupported",
                    "The /run endpoint is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            return ExecuteOnMainThread(() => DoRun(runRequest), "run");
        }

        public ApiResponse Stop(RouteRequest request)
        {
            string jobId = null;
            if (!string.IsNullOrWhiteSpace(request.Body))
            {
                try
                {
                    var body = JsonCodec.Parse(request.Body);
                    var values = body as IDictionary<string, object>;
                    if (values == null)
                    {
                        return BadRequest("The /stop request body must be a JSON object.");
                    }

                    object jobIdValue;
                    if (values.TryGetValue("job_id", out jobIdValue) && jobIdValue != null)
                    {
                        jobId = jobIdValue as string;
                        if (jobId == null)
                        {
                            return BadRequest("The job_id field must be a string when present.");
                        }
                    }
                }
                catch (JsonCodecException exception)
                {
                    return BadRequest("The /stop request body is not valid JSON: " + exception.Message);
                }
            }

            if (_jobs == null || !_facade.CanRun)
            {
                return BusinessError(
                    "unsupported",
                    "The /stop endpoint is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            try
            {
                return _dispatcher.Invoke(() => DoStop(jobId), 1000);
            }
            catch (BridgeTimeoutException)
            {
                return new ApiResponse(
                    HttpStatus.GatewayTimeout,
                    Envelope.Fail(
                        "bridge_timeout",
                        "The main thread did not process /stop within 1000 ms."));
            }
            catch (Exception exception)
            {
                _log.LogError("stop failed: " + exception);
                return InternalError("Unhandled error in stop.");
            }
        }

        public ApiResponse Pause(RouteRequest request)
        {
            if (!_facade.CanPause)
            {
                return BusinessError(
                    "unsupported",
                    "Pause is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            return ExecuteOnMainThread(() => DoSetPaused(true), "pause");
        }

        public ApiResponse Resume(RouteRequest request)
        {
            if (!_facade.CanPause)
            {
                return BusinessError(
                    "unsupported",
                    "Resume is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            return ExecuteOnMainThread(() => DoSetPaused(false), "resume");
        }

        public ApiResponse Step(RouteRequest request)
        {
            int count = 1;
            if (!string.IsNullOrWhiteSpace(request.Body))
            {
                try
                {
                    var body = JsonCodec.Parse(request.Body) as IDictionary<string, object>;
                    if (body == null)
                    {
                        return BadRequest("The /step request body must be a JSON object.");
                    }

                    object value;
                    if (body.TryGetValue("count", out value) && value != null)
                    {
                        if (!(value is long) && !(value is int))
                        {
                            return BadRequest("The count field must be an integer.");
                        }

                        count = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                    }
                }
                catch (JsonCodecException exception)
                {
                    return BadRequest("The /step request body is not valid JSON: " + exception.Message);
                }
            }

            if (count < 1 || count > 1000)
            {
                return BadRequest("The count field must be between 1 and 1000.");
            }

            if (!_facade.CanStep)
            {
                return BusinessError(
                    "unsupported",
                    "Step is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            return ExecuteOnMainThread(() => DoStep(count), "step");
        }

        public ApiResponse Speed(RouteRequest request)
        {
            double value;
            if (!TryReadSpeedRequest(request.Body, out value, out var error))
            {
                return BadRequest(error);
            }

            if (!_facade.CanSpeed)
            {
                return BusinessError(
                    "unsupported",
                    "Speed control is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            return ExecuteOnMainThread(() => DoSpeed(value), "speed");
        }

        private ApiResponse DoSetPaused(bool paused)
        {
            var mainSim = _facade.GetMainSim();
            if (mainSim == null || !_facade.IsInGame() || _facade.IsSimulating(mainSim))
            {
                return BusinessError(
                    "game_not_ready",
                    "The game is not in a loaded save.",
                    "Load a save and wait for the farm, then retry.");
            }

            if (!_facade.IsExecuting(mainSim))
            {
                return BusinessError("not_running", "No code is executing.");
            }

            if (!_jobs.SetPaused(paused))
            {
                return BusinessError(
                    "unsupported",
                    "The simulation could not be paused.",
                    "Check compat_warnings in /health.");
            }

            var job = _jobs.GetActiveJob();
            if (job == null)
            {
                return BusinessError("not_running", "No active job is available.");
            }

            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(job.ToObject()));
        }

        private ApiResponse DoStep(int count)
        {
            var mainSim = _facade.GetMainSim();
            if (mainSim == null || !_facade.IsInGame() || _facade.IsSimulating(mainSim))
            {
                return BusinessError(
                    "game_not_ready",
                    "The game is not in a loaded save.",
                    "Load a save and wait for the farm, then retry.");
            }

            if (!_facade.IsExecuting(mainSim))
            {
                return BusinessError("not_running", "No code is executing.");
            }

            if (!_facade.IsPaused(mainSim))
            {
                return BusinessError(
                    "invalid_argument",
                    "The execution is not paused. Call POST /pause before stepping.",
                    "Pause the job, then retry.");
            }

            var stepMode = _facade.GetStepByStepMode(mainSim);
            if (!stepMode.HasValue)
            {
                return BusinessError(
                    "unsupported",
                    "Single-step is not available on this game build.",
                    "Check compat_warnings in /health.");
            }

            _jobs.RequestSteps(count);
            _jobs.RefreshActiveJob();
            var job = _jobs.GetActiveJob();
            if (job == null)
            {
                return BusinessError("not_running", "No active job is available.");
            }

            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(job.ToObject()));
        }

        private ApiResponse DoSpeed(double requestedValue)
        {
            var mainSim = _facade.GetMainSim();
            if (mainSim == null || !_facade.IsInGame() || _facade.IsSimulating(mainSim))
            {
                return BusinessError(
                    "game_not_ready",
                    "The game is not in a loaded save.",
                    "Load a save and wait for the farm, then retry.");
            }

            var simulation = _facade.GetSimulation(mainSim);
            var previous = _facade.GetSpeedFactor(simulation) ?? 1.0;
            var max = _facade.GetMaxSpeedFactor(mainSim);
            if (requestedValue <= 0.0 || double.IsNaN(requestedValue) || double.IsInfinity(requestedValue))
            {
                return BadRequest("The value field must be a positive number.");
            }

            if (max.HasValue && requestedValue > max.Value)
            {
                return BadRequest(
                    "The value field must not exceed " + max.Value.ToString(CultureInfo.InvariantCulture) + ".");
            }

            if (!_jobs.SetSpeed(requestedValue))
            {
                return BusinessError(
                    "unsupported",
                    "The execution speed could not be changed.",
                    "Check compat_warnings in /health.");
            }

            var data = new SpeedData
            {
                Value = _facade.GetSpeedFactor(simulation) ?? requestedValue,
                PreviousValue = previous,
                MaxValue = max ?? requestedValue
            };
            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(data.ToObject()));
        }

        private static bool TryReadSpeedRequest(string body, out double value, out string error)
        {
            value = 0.0;
            error = null;
            if (string.IsNullOrWhiteSpace(body))
            {
                error = "The /speed request body must be a JSON object with a value field.";
                return false;
            }

            try
            {
                var parsed = JsonCodec.Parse(body) as IDictionary<string, object>;
                if (parsed == null)
                {
                    error = "The /speed request body must be a JSON object.";
                    return false;
                }

                object raw;
                if (!parsed.TryGetValue("value", out raw) || raw == null)
                {
                    error = "The /speed request body requires a value field.";
                    return false;
                }

                if (raw is double)
                {
                    value = (double)raw;
                }
                else if (raw is long)
                {
                    value = (long)raw;
                }
                else if (raw is int)
                {
                    value = (int)raw;
                }
                else
                {
                    error = "The value field must be a number.";
                    return false;
                }
            }
            catch (JsonCodecException exception)
            {
                error = "The /speed request body is not valid JSON: " + exception.Message;
                return false;
            }

            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0.0)
            {
                error = "The value field must be a positive number.";
                return false;
            }

            return true;
        }

        public ApiResponse Screenshot(RouteRequest request)
        {
            string format = "png";
            int quality = 75;
            string value;
            if (request != null && request.Query.TryGetValue("format", out value) && !string.IsNullOrEmpty(value))
            {
                format = value.Trim().ToLowerInvariant();
                if (format != "png" && format != "jpg" && format != "jpeg")
                {
                    return BadRequest("The format query parameter must be png or jpg.");
                }

                if (format == "jpeg")
                {
                    format = "jpg";
                }
            }

            if (request != null && request.Query.TryGetValue("quality", out value) && !string.IsNullOrEmpty(value))
            {
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out quality) ||
                    quality < 1 || quality > 100)
                {
                    return BadRequest("The quality query parameter must be between 1 and 100.");
                }
            }

            return ExecuteOnMainThread(() => DoScreenshot(format, quality), "screenshot");
        }

        public ApiResponse Validate(RouteRequest request)
        {
            IList<string> files;
            if (!TryReadValidateRequest(request.Body, out files, out var error))
            {
                return BadRequest(error);
            }

            if (!_facade.CanValidate)
            {
                return BusinessError(
                    "unsupported",
                    "Validation is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            return ExecuteOnMainThread(() => DoValidate(files), "validate");
        }

        private ApiResponse DoScreenshot(string format, int quality)
        {
            if (!_facade.IsInGame())
            {
                return BusinessError("game_not_ready", "The game is not in a loaded save.");
            }

            var width = Screen.width;
            var height = Screen.height;
            if (width <= 0 || height <= 0)
            {
                return BusinessError(
                    "screenshot_unavailable",
                    "The game window has no renderable size.",
                    "Restore the game window and retry.");
            }

            var texture = ScreenCapture.CaptureScreenshotAsTexture();
            if (texture == null || texture.width <= 0 || texture.height <= 0)
            {
                return BusinessError(
                    "screenshot_unavailable",
                    "The game did not return a screenshot texture.",
                    "Restore the game window and retry.");
            }

            byte[] bytes;
            string contentType;
            try
            {
                if (format == "jpg")
                {
                    bytes = ImageConversion.EncodeToJPG(texture, quality);
                    contentType = "image/jpeg";
                }
                else
                {
                    bytes = ImageConversion.EncodeToPNG(texture);
                    contentType = "image/png";
                }
            }
            catch (Exception exception)
            {
                _log.LogError("Screenshot encoding failed: " + exception);
                return BusinessError(
                    "screenshot_unavailable",
                    "The screenshot could not be encoded.",
                    "Restore the game window and retry.");
            }
            finally
            {
                UnityEngine.Object.Destroy(texture);
            }

            if (bytes == null || bytes.Length == 0)
            {
                return BusinessError("screenshot_unavailable", "The screenshot is empty.");
            }

            return new ApiResponse(HttpStatus.Ok, bytes, contentType);
        }

        private ApiResponse DoValidate(IList<string> files)
        {
            var mainSim = _facade.GetMainSim();
            if (mainSim == null || !_facade.IsInGame() || _facade.IsSimulating(mainSim))
            {
                return BusinessError(
                    "game_not_ready",
                    "The game is not in a loaded save.",
                    "Load a save and wait for the farm, then retry.");
            }

            if (_facade.IsExecuting(mainSim))
            {
                return BusinessError(
                    "already_running",
                    "Code is executing. Stop it before validating.",
                    "Use POST /stop, then retry.");
            }

            var workspace = _facade.GetWorkspace(mainSim);
            if (workspace == null)
            {
                return BusinessError("game_not_ready", "The code workspace is not loaded yet.");
            }

            var data = new ValidateData
            {
                Ok = true,
                Files = new List<ValidateFile>()
            };

            foreach (var file in files)
            {
                var result = new ValidateFile { Name = file, Ok = true, Errors = new List<ValidateError>() };
                if (!CodeFileName.IsValidPyFileName(file) || CodeFileName.IsBuiltins(file))
                {
                    data.Ok = false;
                    result.Ok = false;
                    result.Errors.Add(new ValidateError
                    {
                        Message = "Invalid or read-only code file name."
                    });
                    data.Files.Add(result);
                    continue;
                }

                var windowName = Path.GetFileNameWithoutExtension(file);
                var actualName = _facade.FindCodeWindowName(workspace, windowName);
                if (actualName == null)
                {
                    data.Ok = false;
                    result.Ok = false;
                    result.Errors.Add(new ValidateError
                    {
                        Message = "No code window is open for " + file + "."
                    });
                    data.Files.Add(result);
                    continue;
                }

                var window = _facade.GetWindow(workspace, actualName);
                string content;
                bool running;
                try
                {
                    if (window == null ||
                        !_facade.TryGetCodeWindowContent(workspace, actualName, out content, out running))
                    {
                        data.Ok = false;
                        result.Ok = false;
                        result.Errors.Add(new ValidateError { Message = "The code window is unavailable." });
                        data.Files.Add(result);
                        continue;
                    }
                }
                catch (Exception exception)
                {
                    data.Ok = false;
                    result.Ok = false;
                    result.Errors.Add(new ValidateError { Message = Unwrap(exception).Message });
                    data.Files.Add(result);
                    continue;
                }

                object node = null;
                Exception parseException = null;
                try
                {
                    node = _facade.ParseCodeWindow(window);
                }
                catch (Exception exception)
                {
                    parseException = Unwrap(exception);
                }

                if (parseException != null)
                {
                    data.Ok = false;
                    result.Ok = false;
                    result.Errors.Add(BuildValidateError(content, parseException.Message, null));
                }
                else if (node == null)
                {
                    var errorText = _facade.GetCodeWindowErrorString(window);
                    var startIndex = _facade.GetCodeWindowErrorStartIndex(window);
                    if (!string.IsNullOrEmpty(errorText))
                    {
                        data.Ok = false;
                        result.Ok = false;
                        result.Errors.Add(BuildValidateError(content, errorText, startIndex));
                    }
                }

                data.Files.Add(result);
            }

            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(data.ToObject()));
        }

        private static ValidateError BuildValidateError(string content, string message, int? startIndex)
        {
            var result = new ValidateError { Message = message };
            if (startIndex.HasValue && startIndex.Value >= 0 && startIndex.Value <= content.Length)
            {
                var index = startIndex.Value;
                var line = 1;
                var column = 1;
                for (var position = 0; position < index; position++)
                {
                    if (content[position] == '\n')
                    {
                        line++;
                        column = 1;
                    }
                    else
                    {
                        column++;
                    }
                }

                result.Line = line;
                result.Column = column;
            }

            return result;
        }

        private static bool TryReadValidateRequest(
            string body,
            out IList<string> files,
            out string error)
        {
            files = new List<string>();
            error = null;
            if (string.IsNullOrWhiteSpace(body))
            {
                error = "The /validate request body must be a JSON object.";
                return false;
            }

            try
            {
                var parsed = JsonCodec.Parse(body) as IDictionary<string, object>;
                if (parsed == null)
                {
                    error = "The /validate request body must be a JSON object.";
                    return false;
                }

                object fileValue;
                if (parsed.TryGetValue("file", out fileValue))
                {
                    var file = fileValue as string;
                    if (string.IsNullOrWhiteSpace(file))
                    {
                        error = "The file field must be a non-empty string.";
                        return false;
                    }

                    files.Add(file.Trim());
                }

                object filesValue;
                if (parsed.TryGetValue("files", out filesValue))
                {
                    var array = filesValue as IEnumerable;
                    if (array == null)
                    {
                        error = "The files field must be an array of strings.";
                        return false;
                    }

                    foreach (var item in array)
                    {
                        var file = item as string;
                        if (string.IsNullOrWhiteSpace(file))
                        {
                            error = "The files field must contain non-empty strings.";
                            return false;
                        }

                        files.Add(file.Trim());
                    }
                }

                if (files.Count == 0)
                {
                    error = "Provide file or files.";
                    return false;
                }

                return true;
            }
            catch (JsonCodecException exception)
            {
                error = "The /validate request body is not valid JSON: " + exception.Message;
                return false;
            }
        }

        public ApiResponse Unlock(RouteRequest request)
        {
            var parsed = UnlockRequestParser.Parse(request.Body);
            if (!parsed.Ok)
            {
                if (parsed.IsBadRequest)
                {
                    return BadRequest(parsed.ErrorMessage);
                }

                return BusinessError(parsed.ErrorCode, parsed.ErrorMessage);
            }

            if (!_facade.CanUnlock)
            {
                return BusinessError(
                    "unsupported",
                    "The /unlock endpoint is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            return ExecuteOnMainThread(() => DoUnlock(parsed.Request), "unlock");
        }

        public ApiResponse Jobs(RouteRequest request)
        {
            if (_jobs == null || !_facade.CanRun)
            {
                return BusinessError(
                    "unsupported",
                    "The /jobs endpoint is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            var data = new JobsData { Jobs = _jobs.ListJobs() };
            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(data.ToObject()));
        }

        public ApiResponse JobDetail(RouteRequest request)
        {
            if (_jobs == null || !_facade.CanRun)
            {
                return BusinessError(
                    "unsupported",
                    "The /jobs endpoint is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            var id = ReadPathParameter(request, "id");
            if (string.IsNullOrEmpty(id))
            {
                return BusinessError("not_found", "The job id is missing.");
            }

            var job = _jobs.GetJob(id);
            if (job == null)
            {
                return BusinessError("not_found", "No job matches " + id + ".");
            }

            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(job.ToObject()));
        }

        public ApiResponse JobOutput(RouteRequest request)
        {
            if (_jobs == null || !_facade.CanRun)
            {
                return BusinessError(
                    "unsupported",
                    "The /jobs endpoint is not supported by this game build.",
                    "Check compat_warnings in /health.");
            }

            var id = ReadPathParameter(request, "id");
            if (string.IsNullOrEmpty(id))
            {
                return BusinessError("not_found", "The job id is missing.");
            }

            long since;
            if (!TryReadLongQuery(request, "since", 0, out since) || since < 0)
            {
                return BadRequest("The since query parameter must be a non-negative integer.");
            }

            int limit;
            if (!TryReadIntQuery(request, "limit", OutputRingBuffer.DefaultReadLimit, out limit) || limit <= 0)
            {
                return BadRequest("The limit query parameter must be a positive integer.");
            }

            if (limit > OutputRingBuffer.MaxLines)
            {
                limit = OutputRingBuffer.MaxLines;
            }

            var output = _jobs.ReadOutput(id, since, limit);
            if (output == null)
            {
                return BusinessError("not_found", "No job matches " + id + ".");
            }

            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(output.ToObject()));
        }

        private ApiResponse DoRun(RunRequest request)
        {
            var result = _jobs.Run(request);
            if (!result.Ok)
            {
                return BusinessError(result.ErrorCode, result.ErrorMessage, result.Hint);
            }

            var warnings = new List<WarningInfo>(_facade.Warnings);
            if (result.Warnings != null)
            {
                foreach (var warning in result.Warnings)
                {
                    if (warning != null)
                    {
                        AddWarning(warnings, warning.Code, warning.Message, warning.Details);
                    }
                }
            }

            var job = result.Job;
            return new ApiResponse(
                HttpStatus.Ok,
                Envelope.Ok(
                    new Dictionary<string, object>
                    {
                        { "job_id", job.Id },
                        { "state", job.State }
                    },
                    warnings));
        }

        private ApiResponse DoStop(string jobId)
        {
            var result = _jobs.Stop(jobId);
            if (!result.Ok)
            {
                return BusinessError(result.ErrorCode, result.ErrorMessage, result.Hint);
            }

            var data = new StopResult
            {
                JobId = result.Job == null ? null : result.Job.Id,
                State = JobStates.Stopped,
                Restored = false,
                TransactionId = null
            };

            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(data.ToObject()));
        }

        private ApiResponse DoUnlock(UnlockRequest request)
        {
            var mainSim = _facade.GetMainSim();
            if (mainSim == null ||
                !_facade.IsInGame() ||
                _facade.GetSimulation(mainSim) == null ||
                _facade.IsSimulating(mainSim))
            {
                return BusinessError(
                    "game_not_ready",
                    "The game is not in a loaded save. /unlock is only available after gameplay has started.",
                    "Load a save and wait for the farm, then retry.");
            }

            if (_facade.IsExecuting(mainSim))
            {
                return BusinessError(
                    "already_running",
                    "Code is executing. Stop it before buying unlocks.",
                    "Use POST /stop, then retry.");
            }

            var warnings = new List<WarningInfo>(_facade.Warnings);
            var allUnlocks = _facade.GetAllUnlocks();
            if (allUnlocks == null)
            {
                return UnsupportedUnlock("The game did not return its unlock table.");
            }

            var candidates = new List<UnlockCandidate>();
            var unlocksByName = new Dictionary<string, object>(StringComparer.Ordinal);
            try
            {
                foreach (var unlock in allUnlocks)
                {
                    if (unlock == null)
                    {
                        continue;
                    }

                    var name = _facade.GetUnlockName(unlock);
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    if (!unlocksByName.ContainsKey(name))
                    {
                        unlocksByName.Add(name, unlock);
                    }

                    candidates.Add(new UnlockCandidate(name, _facade.GetUnlockDisplayName(unlock)));
                }
            }
            catch (Exception exception)
            {
                _log.LogError("Could not enumerate unlocks: " + exception);
                return UnsupportedUnlock("The game's unlock table could not be read.");
            }

            var match = UnlockNameResolver.Resolve(request.Name, candidates);
            if (string.Equals(match.Status, UnlockNameMatchStatuses.NotFound, StringComparison.Ordinal))
            {
                return BusinessError(
                    "not_found",
                    "No unlock matches \"" + request.Name + "\".",
                    "Read /state.unlocks for canonical unlock ids.");
            }

            if (string.Equals(match.Status, UnlockNameMatchStatuses.Ambiguous, StringComparison.Ordinal))
            {
                return BusinessError(
                    "ambiguous_name",
                    "The name \"" + request.Name + "\" matches multiple unlocks: " +
                    string.Join(", ", match.Matches) + ".",
                    "Use the canonical unlock id.");
            }

            object target;
            if (match.Candidate == null ||
                !unlocksByName.TryGetValue(match.Candidate.Name, out target))
            {
                return BusinessError(
                    "not_found",
                    "No unlock matches \"" + request.Name + "\".");
            }

            var canonicalName = _facade.GetUnlockName(target);
            var maxLevel = _facade.GetUnlockMaxLevel(target);
            var dlc = _facade.GetUnlockDlc(target);
            if (string.IsNullOrEmpty(canonicalName) || !maxLevel.HasValue || !dlc.HasValue)
            {
                return UnsupportedUnlock("The unlock metadata is incomplete.");
            }

            if (dlc.Value != 0)
            {
                return BusinessError(
                    "surface_only",
                    "The unlock \"" + canonicalName + "\" belongs to a DLC and is not available through this bridge.",
                    "Only base-game unlocks can be bought.");
            }

            var beforeLevel = ReadUnlockLevel(mainSim, canonicalName);
            var inventoryBeforeBlock = _facade.GetInventoryBlock(mainSim);
            var costBlock = _facade.GetUnlockCostBlock(mainSim, target);
            if (!beforeLevel.HasValue || inventoryBeforeBlock == null || costBlock == null)
            {
                return UnsupportedUnlock("Unlock levels, cost, or inventory could not be read.");
            }

            var inventoryBeforeValues = _facade.GetItemBlockValues(inventoryBeforeBlock);
            var costValues = _facade.GetItemBlockValues(costBlock);
            if (inventoryBeforeValues == null || costValues == null)
            {
                return UnsupportedUnlock("Unlock cost or inventory items could not be read.");
            }

            var inventoryBefore = ItemAmounts.FromValues(inventoryBeforeValues, _facade.GetItemName);
            var cost = ItemAmounts.FromValues(costValues, _facade.GetItemName);
            var affordable = TryItemBlockContains(inventoryBeforeBlock, costBlock);
            if (!affordable.HasValue)
            {
                return UnsupportedUnlock("The inventory could not be compared with the unlock cost.");
            }

            var beforeLevelValue = beforeLevel.Value;
            var maxLevelValue = maxLevel.Value;

            if (request.DryRun)
            {
                var dryRunStoppedReason = UnlockStopReasons.ForNextLevel(
                    beforeLevelValue,
                    maxLevelValue,
                    affordable.Value);
                var dryRunResult = new UnlockResult
                {
                    Name = canonicalName,
                    DryRun = true,
                    BeforeLevel = beforeLevelValue,
                    AfterLevel = beforeLevelValue,
                    Cost = UnlockStopReasons.IsMaxLevel(beforeLevelValue, maxLevelValue) ? null : cost,
                    Affordable = affordable.Value,
                    Purchased = 0,
                    StoppedReason = dryRunStoppedReason,
                    InventoryBefore = inventoryBefore,
                    InventoryAfter = inventoryBefore
                };

                return new ApiResponse(
                    HttpStatus.Ok,
                    Envelope.Ok(dryRunResult.ToObject(), warnings));
            }

            var purchased = 0;
            string stoppedReason = null;
            while (purchased < request.Count)
            {
                var currentLevel = ReadUnlockLevel(mainSim, canonicalName);
                var currentCostBlock = _facade.GetUnlockCostBlock(mainSim, target);
                var currentInventoryBlock = _facade.GetInventoryBlock(mainSim);
                if (!currentLevel.HasValue || currentCostBlock == null || currentInventoryBlock == null)
                {
                    stoppedReason = UnlockStopReasons.Unsupported;
                    break;
                }

                var currentAffordable = TryItemBlockContains(currentInventoryBlock, currentCostBlock);
                if (!currentAffordable.HasValue)
                {
                    stoppedReason = UnlockStopReasons.Unsupported;
                    break;
                }

                var nextLevelReason = UnlockStopReasons.ForNextLevel(
                    currentLevel.Value,
                    maxLevelValue,
                    currentAffordable.Value);
                if (nextLevelReason != null)
                {
                    stoppedReason = nextLevelReason;
                    break;
                }

                bool bought;
                try
                {
                    bought = _facade.UnlockOrUpgrade(mainSim, target);
                }
                catch (Exception exception)
                {
                    _log.LogError("UnlockOrUpgrade failed: " + exception);
                    return UnsupportedUnlock(
                        "The game rejected the unlock call: " + Unwrap(exception).Message);
                }

                if (!bought)
                {
                    if (_facade.IsExecuting(mainSim))
                    {
                        return BusinessError(
                            "already_running",
                            "Code started executing while the unlock was being purchased. Stop it and retry.",
                            "Use POST /stop, then retry.");
                    }

                    var rejectedLevel = ReadUnlockLevel(mainSim, canonicalName);
                    var rejectedCostBlock = _facade.GetUnlockCostBlock(mainSim, target);
                    var rejectedInventoryBlock = _facade.GetInventoryBlock(mainSim);
                    if (!rejectedLevel.HasValue ||
                        rejectedCostBlock == null ||
                        rejectedInventoryBlock == null)
                    {
                        stoppedReason = UnlockStopReasons.Unsupported;
                        break;
                    }

                    var rejectedAffordable = TryItemBlockContains(
                        rejectedInventoryBlock,
                        rejectedCostBlock);
                    if (!rejectedAffordable.HasValue)
                    {
                        stoppedReason = UnlockStopReasons.Unsupported;
                        break;
                    }

                    stoppedReason = UnlockStopReasons.AfterRejectedPurchase(
                        rejectedLevel.Value,
                        maxLevelValue,
                        rejectedAffordable.Value,
                        true);
                    break;
                }

                purchased++;
            }

            var afterLevel = ReadUnlockLevel(mainSim, canonicalName);
            var afterInventoryBlock = _facade.GetInventoryBlock(mainSim);
            var afterInventoryValues = _facade.GetItemBlockValues(afterInventoryBlock);
            if (!afterLevel.HasValue || afterInventoryValues == null)
            {
                return UnsupportedUnlock(
                    "The post-purchase unlock level or inventory could not be read; re-read /state to confirm the result.");
            }

            var result = new UnlockResult
            {
                Name = canonicalName,
                DryRun = false,
                BeforeLevel = beforeLevelValue,
                AfterLevel = afterLevel.Value,
                Cost = UnlockStopReasons.IsMaxLevel(beforeLevelValue, maxLevelValue) ? null : cost,
                Affordable = affordable.Value,
                Purchased = purchased,
                StoppedReason = stoppedReason,
                InventoryBefore = inventoryBefore,
                InventoryAfter = ItemAmounts.FromValues(afterInventoryValues, _facade.GetItemName)
            };

            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(result.ToObject(), warnings));
        }

        private int? ReadUnlockLevel(object mainSim, string unlockName)
        {
            var unlocks = _facade.GetUnlocks(mainSim);
            if (unlocks == null)
            {
                return null;
            }

            foreach (DictionaryEntry entry in unlocks)
            {
                var key = entry.Key as string;
                if (string.IsNullOrEmpty(key) ||
                    !string.Equals(key, unlockName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (entry.Value is int)
                {
                    return (int)entry.Value;
                }

                try
                {
                    return Convert.ToInt32(entry.Value, CultureInfo.InvariantCulture);
                }
                catch
                {
                    return null;
                }
            }

            return 0;
        }

        private bool? TryItemBlockContains(object inventoryBlock, object costBlock)
        {
            try
            {
                return _facade.ItemBlockContains(inventoryBlock, costBlock);
            }
            catch (Exception exception)
            {
                _log.LogWarning("Could not compare inventory with unlock cost: " + Unwrap(exception).Message);
                return null;
            }
        }

        /// <summary>
        /// Returns null when the main-thread fallback must not block on the
        /// simulation lock because code is executing (the caller maps that to
        /// bridge_timeout, matching /state and /grid).
        /// </summary>
        private ProgressCapture CaptureProgress(object mainSim, bool includeLocked, bool rejectExecuting)
        {
            if (mainSim == null)
            {
                return ProgressCapture.Failure(
                    "game_not_ready",
                    "The game is not in a loaded save. /progress is only available after gameplay has started.");
            }

            var lockObject = _facade.GetSimulationLock(mainSim);
            if (lockObject == null)
            {
                return ProgressCapture.Failure(
                    "game_not_ready",
                    "The simulation is not ready yet.");
            }

            if (rejectExecuting && _facade.IsExecuting(mainSim) && !_facade.IsPaused(mainSim))
            {
                return null;
            }

            lock (lockObject)
            {
                if (_facade.GetSimulation(mainSim) == null)
                {
                    return ProgressCapture.Failure(
                        "game_not_ready",
                        "The game is not in a loaded save. /progress is only available after gameplay has started.");
                }

                if (_facade.IsSimulating(mainSim))
                {
                    return ProgressCapture.Failure(
                        "game_not_ready",
                        "The game is simulating. Tech tree progress is only readable during normal gameplay.",
                        "Stop the simulation and retry.");
                }

                if (rejectExecuting && _facade.IsExecuting(mainSim) && !_facade.IsPaused(mainSim))
                {
                    return null;
                }

                return CaptureProgressLocked(mainSim, includeLocked);
            }
        }

        private ProgressCapture CaptureProgressLocked(object mainSim, bool includeLocked)
        {
            var allUnlocks = _facade.GetAllUnlocks();
            if (allUnlocks == null)
            {
                return ProgressCapture.Unsupported(
                    "ResourceManager.GetAllUnlocks() returned nothing.");
            }

            var levels = _facade.GetUnlocks(mainSim);
            if (levels == null)
            {
                return ProgressCapture.Unsupported(
                    "MainSim.GetUnlocks() returned nothing.");
            }

            var inventory = _facade.GetInventoryBlock(mainSim);
            if (inventory == null)
            {
                return ProgressCapture.Unsupported(
                    "MainSim.GetInventory() returned nothing.");
            }

            var levelByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var levelFallbacks = 0;
            foreach (DictionaryEntry entry in levels)
            {
                var key = entry.Key as string;
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                int level;
                if (TryReadLevel(entry.Value, out level))
                {
                    levelByName[key] = level;
                }
                else
                {
                    levelFallbacks++;
                }
            }

            var warnings = new List<WarningInfo>();
            if (levelFallbacks > 0)
            {
                AddWarning(
                    warnings,
                    "progress_level_unavailable",
                    "MainSim.GetUnlocks() returned " + levelFallbacks +
                    " non-integer levels; affected unlocks are treated as level 0.");
            }

            var snapshots = new List<UnlockSnapshot>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var sourceCount = 0;
            var unreadable = 0;

            foreach (var unlock in allUnlocks)
            {
                sourceCount++;
                if (unlock == null)
                {
                    unreadable++;
                    continue;
                }

                var id = _facade.GetUnlockName(unlock);
                if (string.IsNullOrEmpty(id))
                {
                    unreadable++;
                    AddWarning(
                        warnings,
                        "progress_unlock_unavailable",
                        "An unlock entry has no unlockName and was skipped.");
                    continue;
                }

                if (!seen.Add(id))
                {
                    continue;
                }

                var dlc = _facade.GetUnlockDlc(unlock);
                if (!dlc.HasValue)
                {
                    AddWarning(
                        warnings,
                        "progress_dlc_unavailable",
                        "UnlockSO.dlc could not be read for " + id +
                        "; it is treated as base-game content.");
                }
                else if (dlc.Value != 0)
                {
                    // The first /progress contract only covers base-game unlocks.
                    continue;
                }

                var maxLevel = _facade.GetUnlockMaxLevel(unlock);
                if (!maxLevel.HasValue)
                {
                    AddWarning(
                        warnings,
                        "progress_max_level_unavailable",
                        "UnlockSO.maxUnlockLevel could not be read for " + id +
                        "; max_level defaults to 0.");
                }

                int level;
                if (!levelByName.TryGetValue(id, out level))
                {
                    level = 0;
                }

                var maxed = maxLevel.HasValue && maxLevel.Value > 0 && level >= maxLevel.Value;

                IDictionary<string, int> cost = null;
                bool? affordable = null;
                if (!maxed)
                {
                    var costBlock = _facade.GetUnlockCostBlock(mainSim, unlock);
                    if (costBlock == null)
                    {
                        AddWarning(
                            warnings,
                            "progress_cost_unavailable",
                            "The next-level cost could not be read for " + id + ".");
                    }
                    else
                    {
                        var values = _facade.GetItemBlockValues(costBlock);
                        if (values == null)
                        {
                            AddWarning(
                                warnings,
                                "progress_cost_unavailable",
                                "The next-level cost items could not be read for " + id + ".");
                        }
                        else
                        {
                            cost = ItemAmounts.FromValues(values, _facade.GetItemName);
                        }

                        affordable = TryItemBlockContains(inventory, costBlock);
                        if (!affordable.HasValue)
                        {
                            AddWarning(
                                warnings,
                                "progress_affordable_unavailable",
                                "The inventory could not be compared with the next-level cost for " + id + ".");
                        }
                    }
                }

                var parent = EmptyToNull(_facade.GetUnlockParent(unlock));
                var docsId = EmptyToNull(_facade.GetUnlockDocs(unlock));

                var requirements = new List<string>();
                if (parent != null)
                {
                    requirements.Add(parent);
                }

                string additionalName;
                int additionalLevel;
                if (_facade.TryGetUnlockAdditionalRequirement(
                        unlock,
                        out additionalName,
                        out additionalLevel) &&
                    !requirements.Contains(additionalName))
                {
                    // Keep requirements as stable unlock ids; the level gate is
                    // not encoded into the string.
                    requirements.Add(additionalName);
                }

                var displayName = _facade.GetUnlockDisplayName(unlock);
                if (string.IsNullOrEmpty(displayName))
                {
                    displayName = id;
                }

                snapshots.Add(new UnlockSnapshot
                {
                    Id = id,
                    Name = displayName,
                    Level = level,
                    MaxLevel = maxLevel.HasValue ? maxLevel.Value : 0,
                    Cost = cost,
                    Affordable = affordable,
                    Parent = parent,
                    Requirements = requirements,
                    DocsId = docsId,
                    Dlc = false
                });
            }

            if (sourceCount == 0)
            {
                return ProgressCapture.Unsupported(
                    "ResourceManager.GetAllUnlocks() returned an empty table.");
            }

            if (snapshots.Count == 0 && unreadable > 0)
            {
                return ProgressCapture.Unsupported(
                    "The tech tree unlock table could not be read.");
            }

            return ProgressCapture.Success(
                ProgressMapper.Build(snapshots, includeLocked),
                warnings);
        }

        private static bool TryReadLevel(object value, out int level)
        {
            level = 0;
            if (value is int)
            {
                level = (int)value;
                return true;
            }

            if (value == null)
            {
                return false;
            }

            try
            {
                level = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string EmptyToNull(string value)
        {
            return string.IsNullOrEmpty(value) ? null : value;
        }

        private static ApiResponse UnsupportedUnlock(string message)
        {
            return BusinessError(
                "unsupported",
                message,
                "Check compat_warnings in /health.");
        }

        private static Exception Unwrap(Exception exception)
        {
            var invocation = exception as System.Reflection.TargetInvocationException;
            return invocation != null && invocation.InnerException != null
                ? invocation.InnerException
                : exception;
        }

        private static string ReadPathParameter(RouteRequest request, string name)
        {
            if (request == null || request.PathParameters == null)
            {
                return null;
            }

            string value;
            return request.PathParameters.TryGetValue(name, out value) ? value : null;
        }

        private static bool TryReadLongQuery(RouteRequest request, string name, long defaultValue, out long value)
        {
            value = defaultValue;
            string text;
            if (request == null || !request.Query.TryGetValue(name, out text))
            {
                return true;
            }

            return long.TryParse(
                text,
                System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture,
                out value);
        }

        private static bool TryReadIntQuery(RouteRequest request, string name, int defaultValue, out int value)
        {
            value = defaultValue;
            string text;
            if (request == null || !request.Query.TryGetValue(name, out text))
            {
                return true;
            }

            return int.TryParse(
                text,
                System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture,
                out value);
        }

        private ApiResponse BuildHealth()
        {
            var warnings = new List<WarningInfo>(_facade.Warnings);
            var saveDir = _facade.GetSaveDir();
            var language = _facade.GetLanguage();
            var docsDir = _facade.GetDocsDir();
            var gameBuild = _facade.GetGameBuild();
            var gameVersion = _facade.GetGameVersion();

            if (string.IsNullOrEmpty(saveDir))
            {
                AddWarning(warnings, "save_dir_unavailable", "The active save directory could not be resolved.");
            }
            else if (!Directory.Exists(saveDir))
            {
                AddWarning(warnings, "save_dir_missing", "The active save directory does not exist: " + saveDir);
            }

            if (string.IsNullOrEmpty(language))
            {
                AddWarning(warnings, "language_unavailable", "The game language could not be resolved.");
            }

            if (string.IsNullOrEmpty(docsDir))
            {
                AddWarning(warnings, "docs_dir_unavailable", "The game docs directory could not be resolved.");
            }
            else if (!Directory.Exists(docsDir))
            {
                AddWarning(warnings, "docs_dir_missing", "The game docs directory does not exist: " + docsDir);
            }

            if (string.IsNullOrEmpty(gameBuild))
            {
                AddWarning(warnings, "game_build_unavailable", "The game build id is not available.");
            }

            if (string.IsNullOrEmpty(gameVersion))
            {
                AddWarning(warnings, "game_version_unavailable", "Application.version is empty.");
            }

            if (!_facade.CanUnlock)
            {
                AddWarning(
                    warnings,
                    "unlock_unavailable",
                    "Unlock bindings are incomplete; POST /unlock is disabled.");
            }

            if (!_facade.CanGrid)
            {
                AddWarning(
                    warnings,
                    "grid_unavailable",
                    "Grid bindings are incomplete; GET /grid is disabled.");
            }

            if (!_facade.CanProgress)
            {
                AddWarning(
                    warnings,
                    "progress_unavailable",
                    "Progress bindings are incomplete; GET /progress is disabled.");
            }

            if (!_facade.CanRules)
            {
                AddWarning(
                    warnings,
                    "rules_unavailable",
                    "Rules bindings are incomplete; GET /rules is disabled.");
            }

            var data = new HealthData
            {
                InGame = _facade.IsInGame(),
                ApiVersion = PluginInfo.ApiVersion,
                PluginVersion = PluginInfo.Version,
                GameBuild = gameBuild,
                GameVersion = gameVersion,
                Port = _portProvider(),
                SaveDir = saveDir,
                DocsDir = docsDir,
                Language = language,
                Capabilities = CapabilitiesData.Create(
                    _facade.CanState,
                    _facade.CanRefresh,
                    _facade.CanRun,
                    _facade.CanUnlock,
                    _facade.CanGrid,
                    _facade.CanProgress,
                    _facade.CanRules,
                    _facade.CanPause,
                    _facade.CanStep,
                    _facade.CanSpeed,
                    true,
                    _facade.CanValidate,
                    _facade.CanReadGameTime),
                CompatWarnings = warnings
            };

            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(data.ToObject(), warnings));
        }

        private ApiResponse BuildFiles()
        {
            if (!GameDataGate.IsReady(_facade.IsInGame()))
            {
                return GameDataGate.NotReady("/files");
            }

            var saveDir = _facade.GetSaveDir();
            if (string.IsNullOrEmpty(saveDir) || !Directory.Exists(saveDir))
            {
                return BusinessError(
                    "game_not_ready",
                    "The game is not in a save. Load a save and try again.");
            }

            string[] paths;
            try
            {
                paths = Directory.GetFiles(saveDir, "*.py", SearchOption.TopDirectoryOnly);
            }
            catch (Exception exception)
            {
                _log.LogError("Could not list code files: " + exception);
                return InternalError("Could not list code files.");
            }

            Array.Sort(paths, StringComparer.OrdinalIgnoreCase);

            var warnings = new List<WarningInfo>();
            var mainSim = _facade.GetMainSim();
            var workspace = _facade.GetWorkspace(mainSim);
            var files = new List<FileMetadata>();

            foreach (var path in paths)
            {
                var name = Path.GetFileName(path);
                if (!CodeFileName.IsValidPyFileName(name))
                {
                    AddWarning(
                        warnings,
                        "invalid_file_name",
                        "Skipped an invalid code file name: " + name,
                        new Dictionary<string, object> { { "file", name } });
                    continue;
                }

                long size;
                DateTime lastWriteTime;
                try
                {
                    var fileInfo = new FileInfo(path);
                    size = fileInfo.Length;
                    lastWriteTime = fileInfo.LastWriteTime;
                }
                catch (Exception exception)
                {
                    AddWarning(
                        warnings,
                        "file_metadata_failed",
                        "Could not read metadata for " + name + ": " + exception.Message,
                        new Dictionary<string, object> { { "file", name } });
                    continue;
                }

                var windowName = Path.GetFileNameWithoutExtension(name);
                object window;
                var windowOpen = _facade.TryGetWindow(workspace, windowName, out window);

                files.Add(new FileMetadata
                {
                    Name = name,
                    Size = size,
                    Mtime = new DateTimeOffset(lastWriteTime),
                    Md5 = TryComputeMd5(path, name, warnings),
                    WindowOpen = windowOpen,
                    Running = windowOpen && _facade.IsWindowExecuting(window),
                    Readonly = CodeFileName.IsBuiltins(name)
                });
            }

            var data = new FilesData
            {
                SaveDir = saveDir,
                Files = files
            };

            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(data.ToObject(), warnings));
        }

        private ApiResponse BuildFileContent(string fileName)
        {
            if (!GameDataGate.IsReady(_facade.IsInGame()))
            {
                return GameDataGate.NotReady("/files/" + fileName);
            }

            var mainSim = _facade.GetMainSim();
            if (mainSim == null)
            {
                return BusinessError(
                    "game_not_ready",
                    "The game is not in a save. Load a save and try again.");
            }

            var workspace = _facade.GetWorkspace(mainSim);
            if (workspace == null)
            {
                return BusinessError(
                    "game_not_ready",
                    "The code workspace is not loaded yet.");
            }

            var windowName = Path.GetFileNameWithoutExtension(fileName);
            var openName = _facade.FindCodeWindowName(workspace, windowName);
            if (openName == null)
            {
                var hint = CodeFileName.IsBuiltins(fileName)
                    ? "The __builtins__.py window is created by the game, not by POST /refresh."
                    : "Run POST /refresh to open windows for top-level save files.";
                return BusinessError(
                    "not_found",
                    "No code window is open for \"" + fileName + "\".",
                    hint);
            }

            string content;
            bool running;
            try
            {
                if (!_facade.TryGetCodeWindowContent(workspace, openName, out content, out running))
                {
                    return BusinessError(
                        "not_found",
                        "No code window is open for \"" + fileName + "\".");
                }
            }
            catch (Exception exception)
            {
                _log.LogError("Could not read live code window " + openName + ": " + exception);
                return BusinessError(
                    "unsupported",
                    "The live code window for \"" + fileName + "\" could not be read.",
                    "Check compat_warnings in /health.");
            }

            FileContent data;
            try
            {
                data = FileContent.CreateLive(openName + ".py", content, running);
            }
            catch (Exception exception)
            {
                _log.LogError("Could not build FileContent for " + openName + ": " + exception);
                return InternalError("Could not build the live file response.");
            }

            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(data.ToObject(), _facade.Warnings));
        }

        private ApiResponse DoRefresh()
        {
            if (!GameDataGate.IsReady(_facade.IsInGame()))
            {
                return GameDataGate.NotReady("/refresh");
            }

            var mainSim = _facade.GetMainSim();
            if (mainSim == null)
            {
                return BusinessError(
                    "game_not_ready",
                    "The game is not in a save. Load a save and try again.");
            }

            if (_facade.IsExecuting(mainSim) || _facade.IsSimulating(mainSim))
            {
                return BusinessError(
                    "already_running",
                    "Code is executing or the game is simulating. Stop it before refreshing code windows.",
                    "Use POST /stop in a later capability; this milestone never updates windows while running.");
            }

            var workspace = _facade.GetWorkspace(mainSim);
            if (workspace == null)
            {
                return BusinessError(
                    "game_not_ready",
                    "The code workspace is not loaded yet.");
            }

            var saveDir = _facade.GetSaveDir();
            if (string.IsNullOrEmpty(saveDir) || !Directory.Exists(saveDir))
            {
                return BusinessError(
                    "game_not_ready",
                    "The active save directory could not be found.");
            }

            string[] paths;
            try
            {
                paths = Directory.GetFiles(saveDir, "*.py", SearchOption.TopDirectoryOnly);
            }
            catch (Exception exception)
            {
                _log.LogError("Could not scan code files: " + exception);
                return InternalError("Could not scan code files.");
            }

            var fileNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths)
            {
                var name = Path.GetFileName(path);
                if (!CodeFileName.IsValidPyFileName(name) || CodeFileName.IsBuiltins(name))
                {
                    continue;
                }

                var windowName = Path.GetFileNameWithoutExtension(name);
                if (!string.IsNullOrEmpty(windowName))
                {
                    fileNames[windowName] = path;
                }
            }

            var warnings = new List<WarningInfo>();
            var opened = 0;
            var updated = 0;
            var refreshed = 0;
            var closed = 0;

            foreach (var pair in fileNames)
            {
                long fileLength;
                try
                {
                    fileLength = new FileInfo(pair.Value).Length;
                }
                catch (Exception exception)
                {
                    AddWarning(
                        warnings,
                        "file_read_failed",
                        "Could not inspect " + pair.Key + ".py: " + exception.Message,
                        new Dictionary<string, object> { { "file", pair.Key + ".py" } });
                    continue;
                }

                if (fileLength > MaxCodeFileBytes)
                {
                    AddWarning(
                        warnings,
                        "file_too_large",
                        "Skipped " + pair.Key + ".py because it exceeds the 1 MB code file limit.",
                        new Dictionary<string, object> { { "file", pair.Key + ".py" } });
                    continue;
                }

                string code;
                try
                {
                    code = File.ReadAllText(pair.Value, Encoding.UTF8);
                }
                catch (Exception exception)
                {
                    AddWarning(
                        warnings,
                        "file_read_failed",
                        "Could not read " + pair.Key + ".py: " + exception.Message,
                        new Dictionary<string, object> { { "file", pair.Key + ".py" } });
                    continue;
                }

                var existingName = _facade.FindCodeWindowName(workspace, pair.Key);
                if (existingName != null)
                {
                    var window = _facade.GetWindow(workspace, existingName);
                    if (window == null)
                    {
                        continue;
                    }

                    try
                    {
                        _facade.ApplyExternalCode(window, code);
                        updated++;
                        refreshed++;

                        try
                        {
                            _facade.Parse(window);
                        }
                        catch (Exception parseException)
                        {
                            AddWarning(
                                warnings,
                                "parse_failed",
                                "The window for " + pair.Key + ".py was updated but parsing failed: " + parseException.Message,
                                new Dictionary<string, object> { { "file", pair.Key + ".py" } });
                        }
                    }
                    catch (Exception exception)
                    {
                        AddWarning(
                            warnings,
                            "refresh_update_failed",
                            "Could not update the window for " + pair.Key + ".py: " + exception.Message,
                            new Dictionary<string, object> { { "file", pair.Key + ".py" } });
                    }
                }
                else
                {
                    try
                    {
                        _facade.OpenCodeWindow(
                            workspace,
                            pair.Key,
                            code,
                            Vector2.zero,
                            new Vector2(400f, 300f));
                        opened++;
                        refreshed++;
                    }
                    catch (Exception exception)
                    {
                        AddWarning(
                            warnings,
                            "refresh_open_failed",
                            "Could not open a window for " + pair.Key + ".py: " + exception.Message,
                            new Dictionary<string, object> { { "file", pair.Key + ".py" } });
                    }
                }
            }

            var openNames = _facade.GetCodeWindowNames(workspace);
            foreach (var openName in openNames)
            {
                if (CodeFileName.IsBuiltins(openName + ".py") || fileNames.ContainsKey(openName))
                {
                    continue;
                }

                var window = _facade.GetWindow(workspace, openName);
                if (window == null)
                {
                    continue;
                }

                if (_facade.TryCloseWindow(window))
                {
                    closed++;
                }
                else
                {
                    AddWarning(
                        warnings,
                        "close_window_failed",
                        "Could not close the window for deleted file " + openName + ".py.",
                        new Dictionary<string, object> { { "file", openName + ".py" } });
                }
            }

            var data = new RefreshData
            {
                Refreshed = refreshed,
                Opened = opened,
                Updated = updated,
                Closed = closed,
                Warnings = warnings
            };

            return new ApiResponse(HttpStatus.Ok, Envelope.Ok(data.ToObject(), warnings));
        }

        private string TryComputeMd5(string path, string name, List<WarningInfo> warnings)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var md5 = MD5.Create())
                {
                    var hash = md5.ComputeHash(stream);
                    var builder = new StringBuilder(hash.Length * 2);
                    foreach (var value in hash)
                    {
                        builder.Append(value.ToString("x2", CultureInfo.InvariantCulture));
                    }

                    return builder.ToString();
                }
            }
            catch (Exception exception)
            {
                AddWarning(
                    warnings,
                    "file_hash_failed",
                    "Could not compute MD5 for " + name + ": " + exception.Message,
                    new Dictionary<string, object> { { "file", name } });
                return null;
            }
        }

        private ApiResponse ExecuteOnMainThread(Func<ApiResponse> action, string operation)
        {
            try
            {
                return _dispatcher.Invoke(action, MainThreadTimeoutMs);
            }
            catch (BridgeTimeoutException)
            {
                return new ApiResponse(
                    HttpStatus.GatewayTimeout,
                    Envelope.Fail(
                        "bridge_timeout",
                        "The main thread did not process the request within " + MainThreadTimeoutMs + " ms."));
            }
            catch (Exception exception)
            {
                _log.LogError(operation + " failed: " + exception);
                return InternalError("Unhandled error in " + operation + ".");
            }
        }

        private static ApiResponse BridgeTimeout(string operation)
        {
            return new ApiResponse(
                HttpStatus.GatewayTimeout,
                Envelope.Fail(
                    "bridge_timeout",
                    "The game did not produce a snapshot within " + MainThreadTimeoutMs + " ms (" + operation + ")."));
        }

        private static int RemainingMilliseconds(DateTime deadline)
        {
            var remaining = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
            return remaining > 0 ? remaining : 0;
        }

        private static ApiResponse BadRequest(string message, string hint = null)
        {
            return new ApiResponse(HttpStatus.BadRequest, Envelope.Fail("invalid_argument", message, hint));
        }

        private static ApiResponse BusinessError(string code, string message, string hint = null)
        {
            return new ApiResponse(HttpStatus.Ok, Envelope.Fail(code, message, hint));
        }

        private static ApiResponse InternalError(string message)
        {
            return new ApiResponse(HttpStatus.InternalServerError, Envelope.Fail("internal_error", message));
        }

        private static void AddWarning(List<WarningInfo> warnings, string code, string message, object details = null)
        {
            foreach (var warning in warnings)
            {
                if (string.Equals(warning.Code, code, StringComparison.Ordinal) &&
                    string.Equals(warning.Message, message, StringComparison.Ordinal))
                {
                    return;
                }
            }

            warnings.Add(new WarningInfo(code, message, details));
        }

        private sealed class ProgressCapture
        {
            private ProgressCapture()
            {
            }

            public bool Ok
            {
                get { return ErrorCode == null; }
            }

            public ProgressData Data { get; private set; }

            public string ErrorCode { get; private set; }

            public string ErrorMessage { get; private set; }

            public string Hint { get; private set; }

            public List<WarningInfo> Warnings { get; private set; }

            public static ProgressCapture Success(ProgressData data, List<WarningInfo> warnings)
            {
                return new ProgressCapture
                {
                    Data = data,
                    Warnings = warnings ?? new List<WarningInfo>()
                };
            }

            public static ProgressCapture Failure(string code, string message, string hint = null)
            {
                return new ProgressCapture
                {
                    ErrorCode = code,
                    ErrorMessage = message,
                    Hint = hint
                };
            }

            public static ProgressCapture Unsupported(string message)
            {
                return Failure(
                    "unsupported",
                    message,
                    "Check compat_warnings in /health.");
            }
        }

        private sealed class StateGate
        {
            public bool InGame { get; set; }

            public string GameVersion { get; set; }

            public object MainSim { get; set; }

            public object LockObject { get; set; }
        }
    }
}
