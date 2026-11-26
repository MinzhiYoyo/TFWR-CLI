namespace TFWR.Cli.GameRunTime.Core.Http
{
    /// <summary>
    /// Contract guard for endpoints that read or mutate live game data.
    /// These endpoints are only valid after a save has loaded and gameplay has
    /// started; the menu and loading screens must return game_not_ready.
    /// </summary>
    public static class GameDataGate
    {
        public const string NotReadyCode = "game_not_ready";

        public static bool IsReady(bool inGame)
        {
            return inGame;
        }

        public static ApiResponse NotReady(string operation)
        {
            return new ApiResponse(
                HttpStatus.Ok,
                Envelope.Fail(
                    NotReadyCode,
                    "The game is not in gameplay. " + operation + " is only available after a save has loaded and gameplay has started.",
                    "Load a save, start gameplay, and retry."));
        }
    }
}
