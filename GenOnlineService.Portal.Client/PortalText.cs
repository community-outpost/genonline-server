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

using System.Globalization;
using System.Text.Json;

namespace GenOnlineService.Portal.Client
{
	public static class PortalText
	{
		// Times show in UTC, as the service stores them
		public static string Date(DateTime? value) => value is DateTime time ? time.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "—";

		public static string Day(DateTime value) => value.ToUniversalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

		public static string Ago(DateTime value, DateTime utcNow)
		{
			TimeSpan age = utcNow - value.ToUniversalTime();
			return age.TotalMinutes < 1 ? "just now"
				: age.TotalHours < 1 ? $"{(int)age.TotalMinutes}m ago"
				: age.TotalDays < 1 ? $"{(int)age.TotalHours}h ago"
				: age.TotalDays < 7 ? $"{(int)age.TotalDays}d ago"
				: Date(value);
		}

		// One relative form at every age keeps a column of dates comparable; the exact date is in the tooltip of When
		public static string Recent(DateTime value, DateTime utcNow)
		{
			TimeSpan age = utcNow - value.ToUniversalTime();
			return age.TotalDays < 1 ? Ago(value, utcNow)
				: age.TotalDays < 60 ? $"{(int)age.TotalDays}d ago"
				: age.TotalDays < 730 ? $"{(int)(age.TotalDays / 30.44)}mo ago"
				: $"{(int)(age.TotalDays / 365.25)}y ago";
		}

		public static string Count(int value) => value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

		public static string Initials(string name) => name.Length > 0 ? name.Substring(0, Math.Min(2, name.Length)).ToUpperInvariant() : "?";

		public static string Duration(long? seconds) => seconds is long s ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : "";

		public static string LobbyState(string state) => state switch
		{
			"setup" => "setup",
			"countdown" => "countdown",
			"in_game" => "in a match",
			"complete" => "finished",
			_ => state
		};

		// The ISO 3166-1 codes that have a flag in wwwroot/portal/flags, and XK; GeoIP pseudo codes such as EU, AP or XX have none
		private static readonly HashSet<string> s_flagCountries = new("AD AE AF AG AI AL AM AO AQ AR AS AT AU AW AX AZ BA BB BD BE BF BG BH BI BJ BL BM BN BO BQ BR BS BT BV BW BY BZ CA CC CD CF CG CH CI CK CL CM CN CO CR CU CV CW CX CY CZ DE DJ DK DM DO DZ EC EE EG EH ER ES ET FI FJ FK FM FO FR GA GB GD GE GF GG GH GI GL GM GN GP GQ GR GS GT GU GW GY HK HM HN HR HT HU ID IE IL IM IN IO IQ IR IS IT JE JM JO JP KE KG KH KI KM KN KP KR KW KY KZ LA LB LC LI LK LR LS LT LU LV LY MA MC MD ME MF MG MH MK ML MM MN MO MP MQ MR MS MT MU MV MW MX MY MZ NA NC NE NF NG NI NL NO NP NR NU NZ OM PA PE PF PG PH PK PL PM PN PR PS PT PW PY QA RE RO RS RU RW SA SB SC SD SE SG SH SI SJ SK SL SM SN SO SR SS ST SV SX SY SZ TC TD TF TG TH TJ TK TL TM TN TO TR TT TV TW TZ UA UG UM US UY UZ VA VC VE VG VI VN VU WF WS XK YE YT ZA ZM ZW".Split(' '), StringComparer.Ordinal);

		public static string? CountryFlag(string? country)
		{
			if (country is not { Length: 2 })
			{
				return null;
			}
			string code = country.ToUpperInvariant();
			if (!s_flagCountries.Contains(code))
			{
				return null;
			}
			return "/portal/flags/" + code.ToLowerInvariant() + ".svg";
		}

		public static string Network(long? asn, string? owner) => asn == null ? owner ?? "" : "AS" + asn.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + (owner == null ? "" : " " + owner);

		public static string Bytes(long? bytes) => bytes switch
		{
			null => "",
			< 1024 => $"{bytes} B",
			< 1024 * 1024 => (bytes.Value / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " KB",
			_ => (bytes.Value / (1024.0 * 1024.0)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB"
		};

		public static string MatchType(string? type) => type switch
		{
			"quick_match" => "Quick match",
			"custom" => "Custom lobby",
			_ => "unknown"
		};

		// Self-reported by the client
		public static string Anticheat(int? id) => id switch
		{
			null => "",
			9481 => "Easy Anti-Cheat",
			0 => "GenOnline Anti-Cheat",
			-1 => "None",
			_ => "Unknown (" + id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")"
		};

		public static string Game(string game) => game switch
		{
			"zerohour" => "Zero Hour",
			"generals" => "Generals",
			_ => game
		};

		public static string MatchFlag(string flag) => flag switch
		{
			"no_result" => "no result",
			"anticheat" => "anti-cheat",
			_ => flag
		};

		// A slot's side is the game's PlayerTemplate index (-1 is the random army), in the retail PlayerTemplate.ini order, which differs between the games
		private static readonly string[] s_generalsSides = ["Civilian", "Observer", "USA", "China", "GLA"];
		private static readonly string[] s_zeroHourSides = ["Civilian", "Observer", "USA", "China", "GLA", "Superweapon General", "Laser General", "Air Force General", "Tank General", "Infantry General", "Nuke General", "Toxin General", "Demolition General", "Stealth General", "Boss General"];

		public static string Side(int side, string? game = null)
		{
			string[] names = game == "generals" ? s_generalsSides : s_zeroHourSides;
			return side < 0 ? "Random" : side < names.Length ? names[side] : "Side " + side.ToString(System.Globalization.CultureInfo.InvariantCulture);
		}

		public static string ActorKind(string? kind) => kind switch
		{
			"cli" => "the CLI",
			"service_account" => "a service account",
			"upstream" => "a sign-in provider",
			"automation" => "Automated rule",
			null => "the service",
			_ => kind
		};

		public static (long Id, int Version)? RuleActor(string? name)
		{
			System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(name ?? "", @"^rule:(\d+)@v(\d+)$");
			return match.Success && Int64.TryParse(match.Groups[1].Value, out long id) && Int32.TryParse(match.Groups[2].Value, out int version) ? (id, version) : null;
		}

		public static string RuleActorText(string? name, string? ruleName)
		{
			if (RuleActor(name) is not (long id, int version))
			{
				return ActorKind("automation");
			}
			return "Automated rule " + (String.IsNullOrEmpty(ruleName) ? "#" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) : ruleName) + ", version " + version.ToString(System.Globalization.CultureInfo.InvariantCulture);
		}

		public static string Error(string? code) => code switch
		{
			null or "" => "The request failed.",
			"forbidden" => "Your account may not do this.",
			"unauthorized" => "You are signed out.",
			"csrf" => "The page expired. Reload it and try again.",
			"not_found" => "It no longer exists.",
			"rate_limited" => "Too many requests. Wait a minute.",
			"chat.rate_limited" => "You are sending too fast. Wait a moment.",
			"chat.no_answer" => "No answer came back. Check the chat before sending the line again.",
			"chat.too_long" => "That line is too long.",
			"chat.room_locked" => "That room is locked.",
			"chat.not_friends" => "You can only write to friends. Writing to any player needs the permission to message anyone.",
			"chat.same_match" => "You are in the same match as this player. Write to them after it ends.",
			"service.unavailable" => "That service is not available right now.",
			"name.taken" => "That name is taken.",
			"name.length" => "That name is too short or too long.",
			"name.invalid_characters" => "That name has characters that are not allowed.",
			"name.whitespace" => "A name cannot start or end with a space.",
			"name.reserved" => "That name uses a reserved word.",
			"name.managed" => "Names are managed by the sign-in provider.",
			"name.unavailable" => "Renaming is unavailable right now.",
			"invalid_argument" => "A field is missing or not valid.",
			"moderation.target_outranks" => "That player holds the same or a higher role than you.",
			"moderation.target_offline" => "That player is not connected.",
			"moderation.reason_too_long" => "The reason is too long.",
			"appeal.decided" => "Another reviewer decided this appeal first.",
			"appeal.exists" => "This sanction has an appeal already.",
			"appeal.not_allowed" => "This sanction cannot be appealed.",
			"roles.rank" => "That role ranks the same as or above your own.",
			"discord_bot.in_use" => "That Discord account is already linked to another player.",
			"roles.upstream" => "That role comes from a sign-in provider and follows its sign-ins.",
			"roles.locked" => "The owner role cannot be deleted, renamed or moved.",
			"roles.permission_protected" => "The owner role always keeps the permission to manage roles.",
			"roles.builtin" => "A built-in role cannot be deleted, and owner and admin stay at the top.",
			"roles.exists" => "A role with this name exists already.",
			"roles.position_taken" => "There is no free place there. Pick another place for the role, or reload the page if someone changed the roles meanwhile.",
			"roles.permission_not_held" => "You can only give or take away permissions you hold yourself.",
			"conflict" => "That name is in use, or the token is already revoked, expired or rotated.",
			"token.limit_reached" => "This owner already holds the most active tokens allowed.",
			"account.no_password" => "This account signs in with a provider only and has no password.",
			"account.no_two_factor" => "Two-factor sign-in is not on for this account.",
			"conflict.stale" => "Someone changed this meanwhile. Reload the page and try again.",
			"flag.no_changes" => "The draft holds no change to publish.",
			"flag.in_use" => "The service itself reads this setting, so it cannot be archived or moved out of the service.",
			"flag.exists" => "A setting with this key exists already.",
			"playlist.last_enabled" => "This is the only enabled playlist. Disable it to pause the quick match instead of deleting it.",
			"clan.tag_invalid" => "A clan tag has 2 to 5 letters or digits.",
			"clan.tag_taken" => "Another clan uses that tag or one that looks the same.",
			"clan.already_member" => "That player is in a clan already. A player is in one clan at a time.",
			"clan.account_too_new" => "That account is too new to own a clan, and giving it one needs the clans.age_unrestricted permission.",
			"moderation.banned" => "That player is banned from playing, so cannot own a clan.",
			"chat.muted" => "That player is muted, so cannot own a clan.",
			"clan.tag_reserved" => "That tag is kept for staff and official teams; giving it needs the clans.tags_unrestricted permission.",
			"group.not_member" => "That clan no longer exists.",
			"group.not_owner" => "Only the owner may do this.",
			"group.full" => "The clan is full.",
			_ => "Something went wrong. The service gave the code " + code + "."
		};

		// The clan pages say these codes about another player, the staff chat about the reader
		public static string ChatError(string? code) => code switch
		{
			"chat.muted" => "You are muted, so you cannot send chat.",
			"group.not_member" => "You are not in that group.",
			_ => Error(code)
		};

		public static string RoleError(string? code, string? field) => code != "invalid_argument" || field == null ? Error(code) : field switch
		{
			"name" => "The name needs 2 to 32 lowercase letters, digits or underscores, starting with a letter.",
			"display_name" => "The display name is empty or too long.",
			"color" => "The color must look like #rrggbb.",
			"tag" => "The name tag has at most 16 characters and no square brackets.",
			"description" => "The description is too long.",
			"position" => "That place is not allowed for a role.",
			"permissions" => "A permission is not known or cannot go on a role.",
			"roles" => "The order must list every role once. Reload the page and try again.",
			_ => "This is not valid: " + field + "."
		};

		public static string PlaylistError(string? code, string? field)
		{
			if (code != "invalid_argument" || field == null)
			{
				return Error(code);
			}

			// maps[3].path names the fourth map of the playlist
			int dot = field.IndexOf("].", StringComparison.Ordinal);
			if (field.StartsWith("maps[", StringComparison.Ordinal) && dot > 0 && Int32.TryParse(field.AsSpan(5, dot - 5), out int map))
			{
				return $"Map {map + 1}: " + MapFieldText(field[(dot + 2)..]);
			}

			return field switch
			{
				"name" => "The name needs 1 to 64 characters, with no space at either end.",
				"min_players" => "A match needs at least 2 players.",
				"desired_players" => "The desired players cannot be below the minimum or above 8, the size of a lobby.",
				"min_selected_maps" => "Players must pick at least 1 map and no more than the playlist has enabled.",
				"team_size" => "The team size is none or 1 to 6.",
				"grace_period_s" => "The grace period is 0 to 65 seconds.",
				"maps" => "Every size from the minimum to the desired players needs an enabled map of exactly that size.",
				"map_ids" => "The order must list every map once.",
				"If-Match" => "The page expired. Reload it and try again.",
				_ => "This is not valid: " + field + "."
			};
		}

		private static string MapFieldText(string field) => field switch
		{
			"name" => "the name needs 1 to 128 characters, with no space at either end.",
			"path" => "the file name needs 1 to 128 characters, with no folder, no drive and no .map ending.",
			"max_players" => "the players must fit the playlist, from the minimum to the desired players, and be 2 to 12.",
			"id" => "the map was removed meanwhile. Discard and make your change again.",
			_ => "this is not valid: " + field + "."
		};

		public static string FlagError(string? code, string? field) => code != "invalid_argument" || field == null ? Error(code) : field switch
		{
			"value" => "The value does not fit the type, the limits or the choices of this setting.",
			"rules" => "A targeting rule is not valid: roles must be known roles, countries two-letter codes, a percentage from 1 to 99 and the last rule, and every rule value must fit the setting.",
			"custom" => "The custom flagd targeting is not valid.",
			"comment" => "The note is too long.",
			"If-Match" => "The page expired. Reload it and try again.",
			_ => "This is not valid: " + field + "."
		};
	}

	public static class PortalFlagText
	{
		public static string TypeText(PortalFlag flag)
		{
			string text = flag.Type switch
			{
				"bool" => "on or off",
				"int" => "whole number",
				"number" => "number",
				"choice" => "one of " + String.Join(", ", (flag.Choices ?? []).Select(c => c.Label)),
				_ => "text"
			};
			if (flag.Type == "string")
			{
				return flag.Max is double longest ? $"{text}, at most {Number(longest)} characters" : text;
			}
			if (flag.Min is double min && flag.Max is double max)
			{
				text += $" from {Number(min)} to {Number(max)}";
			}
			else if (flag.Min is double low)
			{
				text += $", at least {Number(low)}";
			}
			else if (flag.Max is double high)
			{
				text += $", at most {Number(high)}";
			}
			return flag.Unit == null ? text : $"{text}, in {flag.Unit}";
		}

		private static string Number(double value) => value.ToString("0.########", CultureInfo.InvariantCulture);

		public static string Display(PortalFlag flag, JsonElement value)
		{
			switch (value.ValueKind)
			{
				case JsonValueKind.True:
					return "on";
				case JsonValueKind.False:
					return "off";
				case JsonValueKind.Undefined:
				case JsonValueKind.Null:
					return "none";
			}
			if (flag.Type == "choice" && flag.Choices?.FirstOrDefault(c => c.Value.GetRawText() == value.GetRawText()) is PortalFlagChoice choice)
			{
				return choice.Label;
			}
			if (value.ValueKind == JsonValueKind.String)
			{
				return "\u201c" + value.GetString() + "\u201d";
			}
			return flag.Unit == null ? value.GetRawText() : value.GetRawText() + " " + flag.Unit;
		}

		public static string RuleText(PortalFlag flag, PortalFlagRule rule)
		{
			string who = rule.Kind switch
			{
				"role" => "role " + String.Join(", ", rule.Values ?? []),
				"client" => "client " + String.Join(", ", rule.Values ?? []),
				"country" => "from " + String.Join(", ", rule.Values ?? []),
				"percentage" => rule.Percent + "% of players",
				_ => rule.Kind
			};
			return who + " \u2192 " + Display(flag, rule.Value);
		}

		public static string TextOf(PortalFlag flag, JsonElement value) => value.ValueKind switch
		{
			JsonValueKind.True => "true",
			JsonValueKind.False => "false",
			JsonValueKind.String when flag.Type != "choice" => value.GetString() ?? "",
			JsonValueKind.Undefined => "",
			_ => value.GetRawText()
		};

		public static bool TryParse(PortalFlag flag, string text, out JsonElement value, out string? problem)
		{
			problem = null;
			string json;
			switch (flag.Type)
			{
				case "bool":
					json = text == "true" ? "true" : "false";
					break;
				case "int":
					if (!long.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long whole))
					{
						problem = "Enter a whole number.";
						value = default;
						return false;
					}
					json = whole.ToString(CultureInfo.InvariantCulture);
					break;
				case "number":
					if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) || !double.IsFinite(number))
					{
						problem = "Enter a number, with a dot for decimals.";
						value = default;
						return false;
					}
					json = number.ToString("R", CultureInfo.InvariantCulture);
					break;
				case "choice":
					json = text;
					break;
				default:
					json = JsonSerializer.Serialize(text);
					break;
			}
			try
			{
				using JsonDocument document = JsonDocument.Parse(json);
				value = document.RootElement.Clone();
			}
			catch (JsonException)
			{
				problem = "Pick one of the choices.";
				value = default;
				return false;
			}
			if ((flag.Type == "int" || flag.Type == "number") && ((flag.Min is double min && value.GetDouble() < min) || (flag.Max is double max && value.GetDouble() > max)))
			{
				problem = "The value is outside its limits: " + TypeText(flag) + ".";
				return false;
			}
			return true;
		}
	}
}
