using System.Globalization;
using System.Xml;

namespace ValleyServer.Lan;

internal static class PlayerIntroduction
{
    // Accept the initial single-peer root for the exact profile this connection was offered.
    // No XML object or client inventory is ever imported into the authoritative world.
    public static FarmhandPreview? Read(ReadOnlySpan<byte> packet, LobbySnapshot offer)
    {
        packet = LobbyProtocol.Unpack(packet);
        var frame = NetReader.Frame(packet, LobbyProtocol.PlayerIntroduction, null, out var id);
        var player = offer.Players.FirstOrDefault(p => p.Id == id);
        // The initial connection header identifies a peer slot, not a second farmer ID.
        if (player == null || frame.Byte() != 1 || frame.Int64() != 2 || frame.Byte() != 0 ||
            frame.Byte() != 1 || frame.UInt32() != 0) return null;
        var xml = frame.Take(frame.Int32());
        if (!frame.Valid || xml.IsEmpty) return null;
        using var fields = new MemoryStream();
        using var writer = new BinaryWriter(fields);
        LobbyProtocol.WriteFarmerFields(writer, player);
        if (!frame.Take(frame.Left).SequenceEqual(fields.GetBuffer().AsSpan(0, (int)fields.Length))) return null;
        return MatchesIdentity(xml, id) ? player : null;
    }

    private static bool MatchesIdentity(ReadOnlySpan<byte> xml, long id)
    {
        using var stream = new MemoryStream(xml.ToArray());
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = LobbyProtocol.MaxPacket
        });
        try
        {
            if (reader.MoveToContent() != XmlNodeType.Element || reader.Name != "Farmer" || reader.NamespaceURI != "") return false;
            bool found = false;
            while (reader.Read())
            {
                if (reader.Depth > 64) return false;
                if (reader.NodeType != XmlNodeType.Element || reader.Depth != 1 || reader.Name != "UniqueMultiplayerID") continue;
                if (found || reader.NamespaceURI != "" || reader.IsEmptyElement || !reader.Read() ||
                    reader.NodeType != XmlNodeType.Text || reader.Value != id.ToString(CultureInfo.InvariantCulture) ||
                    !reader.Read() || reader.NodeType != XmlNodeType.EndElement) return false;
                found = true;
            }
            return found;
        }
        catch (XmlException) { return false; }
    }
}
