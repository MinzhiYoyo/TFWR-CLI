using System;
using System.Diagnostics;
using BepInEx;
using BepInEx.Configuration;
using TFWR.Cli.GameRunTime.Compat;
using TFWR.Cli.GameRunTime.Core.Http;
using TFWR.Cli.GameRunTime.Core.Ports;

namespace TFWR.Cli.GameRunTime
{
    [BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        private ConfigEntry<string> _token;
        private ReflectionFacade _facade;
        private MainThreadDispatcher _dispatcher;
        private SimThreadDispatcher _simDispatcher;
        private JobManager _jobs;
        private BridgeServer _server;
        private int _pid;

        private void Awake()
        {
            try
            {
                _pid = Process.GetCurrentProcess().Id;
                _token = Config.Bind(
                    "Http",
                    "Token",
                    string.Empty,
                    "Optional shared token. When non-empty, all endpoints except /ping require X-TFWR-Token.");

                _facade = new ReflectionFacade(Logger);
                _facade.Initialize();
                _dispatcher = new MainThreadDispatcher();

                _simDispatcher = new SimThreadDispatcher();
                if (!SimulationHook.Install(
                        _facade.GetSimulationRunNextStepMethod(),
                        PluginInfo.Guid + ".simhook",
                        Logger))
                {
                    Logger.LogWarning("The /state endpoint will only serve paused or idle snapshots because the simulation thread hook is unavailable.");
                    _simDispatcher = null;
                }
                else
                {
                    SimulationHook.Dispatcher = _simDispatcher;
                }

                _jobs = new JobManager(_facade, Logger);
                if (!LoggerLevelPatch.Install(
                        _facade.GetLoggerLogErrorMethod(),
                        _facade.GetLoggerLogWarningMethod(),
                        _facade.GetLoggerWriteLogMethod(),
                        PluginInfo.Guid + ".loglevel",
                        Logger))
                {
                    Logger.LogWarning("Output levels will be inferred from line prefixes because the logger level hook is unavailable.");
                }

                var handlers = new EndpointHandlers(
                    _facade,
                    _dispatcher,
                    _simDispatcher,
                    _jobs,
                    () => _server == null ? 0 : _server.Port,
                    Logger);

                var router = new Router();
                router.Add("GET", "/ping", handlers.Ping);
                router.Add("GET", "/health", handlers.Health);
                router.Add("GET", "/state", handlers.State);
                router.Add("GET", "/grid", handlers.Grid);
                router.Add("GET", "/progress", handlers.Progress);
                router.Add("GET", "/rules", handlers.Rules);
                router.Add("GET", "/files", handlers.Files);
                router.AddPattern("GET", "/files/{name}", handlers.FilesContent);
                router.Add("POST", "/refresh", handlers.Refresh);
                router.Add("POST", "/run", handlers.Run);
                router.Add("POST", "/stop", handlers.Stop);
                router.Add("POST", "/pause", handlers.Pause);
                router.Add("POST", "/resume", handlers.Resume);
                router.Add("POST", "/step", handlers.Step);
                router.Add("POST", "/speed", handlers.Speed);
                router.Add("GET", "/screenshot", handlers.Screenshot);
                router.Add("POST", "/validate", handlers.Validate);
                router.Add("POST", "/unlock", handlers.Unlock);
                router.Add("GET", "/jobs", handlers.Jobs);
                router.AddPattern("GET", "/jobs/{id}", handlers.JobDetail);
                router.AddPattern("GET", "/jobs/{id}/output", handlers.JobOutput);

                _server = new BridgeServer(Logger, () => _token == null ? string.Empty : _token.Value, router);
                if (!_server.Start())
                {
                    Logger.LogError("Could not bind 127.0.0.1 on ports " + BridgeServer.FirstPort + "-" + BridgeServer.LastPort + ". The HTTP bridge is disabled.");
                    return;
                }

                try
                {
                    PortFile.Write(
                        PortFile.DefaultPath,
                        new PortInfo
                        {
                            Port = _server.Port,
                            Pid = _pid,
                            ApiVersion = PluginInfo.ApiVersion,
                            UpdatedAt = DateTimeOffset.Now
                        });
                    Logger.LogInfo("Port file written to " + PortFile.DefaultPath);
                }
                catch (Exception exception)
                {
                    Logger.LogError("Could not write the port file: " + exception);
                }

                Logger.LogInfo(PluginInfo.Name + " " + PluginInfo.Version + " initialized.");
            }
            catch (Exception exception)
            {
                Logger.LogError("GameRunTime initialization failed: " + exception);
            }
        }

        private void Update()
        {
            if (_dispatcher == null)
            {
                return;
            }

            try
            {
                _dispatcher.Drain(32);
            }
            catch (Exception exception)
            {
                Logger.LogError("Main thread queue failed: " + exception);
            }

            if (_jobs != null)
            {
                _jobs.Tick();
            }
        }

        private void OnApplicationQuit()
        {
            CleanupPortFile();
        }

        private void OnDestroy()
        {
            SimulationHook.Uninstall();
            LoggerLevelPatch.Uninstall();

            if (_jobs != null)
            {
                try
                {
                    _jobs.Shutdown();
                }
                catch (Exception exception)
                {
                    Logger.LogWarning("Could not release job output handlers: " + exception.Message);
                }
            }

            try
            {
                if (_server != null)
                {
                    _server.Stop();
                }
            }
            catch (Exception exception)
            {
                Logger.LogWarning("Could not stop the HTTP bridge: " + exception.Message);
            }

            CleanupPortFile();
        }

        private void CleanupPortFile()
        {
            try
            {
                if (_pid > 0)
                {
                    PortFile.DeleteIfOwned(PortFile.DefaultPath, _pid);
                }
            }
            catch (Exception exception)
            {
                Logger.LogWarning("Could not remove the port file: " + exception.Message);
            }
        }
    }
}
