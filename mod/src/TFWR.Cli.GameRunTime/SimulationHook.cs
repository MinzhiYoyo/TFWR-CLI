using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;

namespace TFWR.Cli.GameRunTime
{
    /// <summary>
    /// Minimal Harmony hook on Simulation.RunNextStep. The postfix runs on the
    /// simulation thread after each step (including the paused/idle wait) and
    /// drains queued snapshot requests. No game state is read or changed here.
    /// </summary>
    public static class SimulationHook
    {
        public static volatile SimThreadDispatcher Dispatcher;

        private static Harmony _harmony;

        public static bool Install(MethodInfo target, string harmonyId, ManualLogSource log)
        {
            if (target == null)
            {
                return false;
            }

            try
            {
                _harmony = new Harmony(harmonyId);
                var postfix = new HarmonyMethod(
                    typeof(SimulationHook).GetMethod("Postfix", BindingFlags.Static | BindingFlags.Public));
                _harmony.Patch(target, postfix: postfix);
                log.LogInfo("Simulation thread hook installed on " + target.DeclaringType.Name + "." + target.Name + ".");
                return true;
            }
            catch (Exception exception)
            {
                log.LogWarning("Could not install the simulation thread hook: " + exception.Message);
                _harmony = null;
                return false;
            }
        }

        public static void Uninstall()
        {
            Dispatcher = null;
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

        public static void Postfix()
        {
            var dispatcher = Dispatcher;
            if (dispatcher != null)
            {
                dispatcher.Drain(8);
            }
        }
    }
}
