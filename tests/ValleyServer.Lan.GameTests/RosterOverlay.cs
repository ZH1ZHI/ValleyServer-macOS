using System;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;

// Compiled only for --smapi-installer. This local marker never sends mod messages.
public sealed class RosterOverlay : Mod
{
    public override void Entry(IModHelper helper)
    {
        bool rendered = false;
        helper.Events.GameLoop.GameLaunched += (_, _) => Client.AttachToSmapi();
        helper.Events.Display.RenderedHud += (_, e) =>
        {
            if (!Context.IsWorldReady || !Context.IsMultiplayer || Context.IsMainPlayer) return;
            e.SpriteBatch.Draw(Game1.staminaRect, new Rectangle(12, 12, 8, 8), Color.SkyBlue);
            if (rendered) return;
            Console.WriteLine($"CHECK rendered local HUD for {Game1.player.UniqueMultiplayerID}");
            rendered = true;
        };
    }
}

sealed partial class Client
{
    internal static void AttachToSmapi()
    {
        if (!TestingRoster || string.IsNullOrEmpty(Sync))
            throw new InvalidOperationException("Use the isolated capacity test driver");
        Console.WriteLine("SMAPI " + Constants.ApiVersion);
        ObserveConnection();
        GameRunner.instance.Components.Add(new Client(GameRunner.instance, keepInput: true));
    }
}
