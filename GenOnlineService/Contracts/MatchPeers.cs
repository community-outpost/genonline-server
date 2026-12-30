/*
**    GeneralsOnline Game Services - Backend Services for Command & Conquer Generals Online: Zero Hour
**    Copyright (C) 2025  GeneralsOnline Development Team
**
**    This program is free software: you can redistribute it and/or modify
**    it under the terms of the GNU Affero General Public License as
**    published by the Free Software Foundation, either version 3 of the
**    License, or (at your option) any later version.
**
**    This program is distributed in the hope that it will be useful,
**    but WITHOUT ANY WARRANTY; without even the implied warranty of
**    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
**    GNU Affero General Public License for more details.
**
**    You should have received a copy of the GNU Affero General Public License
**    along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/

using System.Text.Json.Serialization;

namespace GenOnlineService.Contracts;

// Which part of a loaded data table the client hashes, every Parts-th row from Part on
public sealed record ContentProbeSelector
{
	public string Table { get; init; } = "";
	public int Part { get; init; }
	public int Parts { get; init; } = 1;
}

public sealed record MatchPeerHealth
{
    [JsonPropertyName("userId")]
    public long UserId { get; init; }
    [JsonPropertyName("silentMs")]
    public int SilentMs { get; init; }
    [JsonPropertyName("linkDown")]
    public bool LinkDown { get; init; }
    [JsonPropertyName("bridgeAttempt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int BridgeAttempt { get; init; }
    [JsonPropertyName("routeReady")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RouteReady { get; init; }
    // The reporter voted to remove this silent player.
    [JsonPropertyName("voted")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Voted { get; init; }
}

public sealed record MatchBridgePeer(
    [property: JsonPropertyName("peerId")] long PeerId,
    [property: JsonPropertyName("attempt")] int Attempt);
