using ValleyServer.Standalone;

namespace ValleyServer.Lan;

internal sealed record ChatInput(long Recipient, string Language, string Text)
{
    // Only built-in languages can be interpreted by a vanilla peer.
    private static readonly string[] Languages = ["en", "ja", "ru", "zh", "pt", "es", "de", "th", "fr", "ko", "it", "tr", "hu"];

    public static ChatInput? Read(ReadOnlySpan<byte> data, long player)
    {
        var r = NetReader.Frame(data, 10, player, out _);
        long recipient = r.Int64();
        int language = r.Int16();
        string text = r.String(3 * 256);
        return r.End && recipient >= 0 && recipient != player && (uint)language < Languages.Length &&
            text.Length is > 0 and <= 256 && !text.Any(char.IsControl) && text.Trim().Length != 0
            ? new(recipient, Languages[language], text.Trim()) : null;
    }

    public static byte[] Encode(ChatMessageAccepted chat, long viewer) => LobbyProtocol.Frame(10, w =>
    {
        w.Write(chat.Scope == ChatScope.Private ? viewer : 0L);
        w.Write((short)Math.Max(0, Array.IndexOf(Languages, chat.Language)));
        w.Write(chat.Text);
    }, chat.PlayerId);
}

internal static partial class LobbyProtocol
{
    internal static byte[] Notice(long player, string text) => Frame(10, w =>
    {
        w.Write(player);
        w.Write((short)0);
        w.Write(text);
    }, HostId);

    internal static bool KnownEmote(string cue) => cue is "happy" or "sad" or "heart" or "exclamation" or "note" or
        "sleep" or "game" or "question" or "x" or "pause" or "blush" or "angry" or "yes" or "no" or "sick" or
        "laugh" or "surprised" or "hi" or "taunt" or "uh" or "music" or "jar";

    internal static byte[] PeerMeal(long id, uint tick, ItemStack food) => Frame(0, w =>
    {
        w.Write(id);
        w.Root(new(tick, 0), root =>
        {
            root.Fields(NetSchema.Farmer, 78);
            root.Write((byte)1);
            root.Write(0u);
            WriteItem(root, food, default);
        });
    }, id);

    internal static byte[] PeerEmote(long id, uint tick, string cue) => Frame(0, w =>
    {
        w.Write(id);
        w.Root(new(tick, 0), root =>
        {
            root.Fields(NetSchema.Farmer, 81);
            root.Write((byte)1);
            root.Write(0u); // Play one event immediately.
            Text(root, cue);
        });
    }, id);
}
