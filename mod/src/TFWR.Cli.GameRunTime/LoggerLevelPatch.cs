using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using TFWR.Cli.GameRunTime.Core.Jobs;

namespace TFWR.Cli.GameRunTime
{
    /// <summary>
    /// Harmony prefixes on Logger.LogError / Logger.LogWarning mark the next
    /// line written through Logger.WriteLog, and a WriteLog prefix keeps the
    /// raw (pre-truncation) message so the ring can flag lines over 1000
    /// characters. Logger.OnOutputChanged fires inside WriteLog, so the event
    /// handler can consume both marks on the same thread.
    /// </summary>
    public static class LoggerLevelPatch
    {
        [ThreadStatic]
        private static string _pendingLevel;

        [ThreadStatic]
        private static string _pendingRawMessage;

        private static Harmony _harmony;
        private static bool _levelDetectionComplete;

        public static bool IsInstalled
        {
            get { return _levelDetectionComplete; }
        }

        public static bool Install(
            MethodInfo logError,
            MethodInfo logWarning,
            MethodInfo writeLog,
            string harmonyId,
            ManualLogSource log)
        {
            if (logError == null && logWarning == null && writeLog == null)
            {
                return false;
            }

            try
            {
                _harmony = new Harmony(harmonyId);
                var errorPrefix = new HarmonyMethod(
                    typeof(LoggerLevelPatch).GetMethod(
                        "ErrorPrefix",
                        BindingFlags.Static | BindingFlags.Public));
                var warningPrefix = new HarmonyMethod(
                    typeof(LoggerLevelPatch).GetMethod(
                        "WarningPrefix",
                        BindingFlags.Static | BindingFlags.Public));
                var postfix = new HarmonyMethod(
                    typeof(LoggerLevelPatch).GetMethod(
                        "Postfix",
                        BindingFlags.Static | BindingFlags.Public));

                var patched = 0;
                var errorPatched = false;
                var warningPatched = false;
                if (logError != null)
                {
                    try
                    {
                        _harmony.Patch(logError, prefix: errorPrefix, postfix: postfix);
                        patched++;
                        errorPatched = true;
                    }
                    catch (Exception exception)
                    {
                        log.LogWarning("Could not patch Logger.LogError: " + exception.Message);
                    }
                }

                if (logWarning != null)
                {
                    try
                    {
                        _harmony.Patch(logWarning, prefix: warningPrefix, postfix: postfix);
                        patched++;
                        warningPatched = true;
                    }
                    catch (Exception exception)
                    {
                        log.LogWarning("Could not patch Logger.LogWarning: " + exception.Message);
                    }
                }

                if (writeLog != null)
                {
                    try
                    {
                        var rawPrefix = new HarmonyMethod(
                            typeof(LoggerLevelPatch).GetMethod(
                                "WriteLogPrefix",
                                BindingFlags.Static | BindingFlags.Public));
                        var rawPostfix = new HarmonyMethod(
                            typeof(LoggerLevelPatch).GetMethod(
                                "WriteLogPostfix",
                                BindingFlags.Static | BindingFlags.Public));
                        _harmony.Patch(writeLog, prefix: rawPrefix, postfix: rawPostfix);
                        patched++;
                    }
                    catch (Exception exception)
                    {
                        log.LogWarning("Could not patch Logger.WriteLog: " + exception.Message);
                    }
                }

                if (patched == 0)
                {
                    _harmony = null;
                    return false;
                }

                _levelDetectionComplete = errorPatched && warningPatched;
                log.LogInfo("Logger level hook installed on " + patched + " method(s).");
                return true;
            }
            catch (Exception exception)
            {
                log.LogWarning("Could not install the logger level hook: " + exception.Message);
                _harmony = null;
                return false;
            }
        }

        public static void Uninstall()
        {
            _levelDetectionComplete = false;
            _pendingLevel = null;
            _pendingRawMessage = null;

            var harmony = _harmony;
            _harmony = null;
            if (harmony == null)
            {
                return;
            }

            try
            {
                harmony.UnpatchSelf();
            }
            catch
            {
                // Best effort during shutdown.
            }
        }

        public static void ErrorPrefix()
        {
            _pendingLevel = OutputLevels.Error;
        }

        public static void WarningPrefix()
        {
            _pendingLevel = OutputLevels.Warning;
        }

        public static void Postfix()
        {
            _pendingLevel = null;
        }

        public static void WriteLogPrefix(string __0)
        {
            _pendingRawMessage = __0;
        }

        public static void WriteLogPostfix()
        {
            _pendingRawMessage = null;
        }

        public static string ConsumeRawMessage()
        {
            var message = _pendingRawMessage;
            _pendingRawMessage = null;
            return message;
        }

        public static void Reset()
        {
            _pendingLevel = null;
            _pendingRawMessage = null;
        }

        public static string ConsumeLevel()
        {
            var level = _pendingLevel;
            _pendingLevel = null;
            return string.IsNullOrEmpty(level) ? OutputLevels.Print : level;
        }
    }
}
