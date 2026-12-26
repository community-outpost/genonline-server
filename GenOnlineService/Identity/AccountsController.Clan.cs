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

using GenOnlineService.Api;
using GenOnlineService.Realtime;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Net;
using System.Text;
using GenOnlineService.Contracts;

namespace GenOnlineService.Identity
{
	// A player acts on their own clan only through the shared ClanActions, the clan comes from the account and never from the form
	public sealed partial class AccountsController
	{
		public const string ClanPath = "/profile/clan";
		private const string ClanNameField = "name";
		private const string ClanTagField = "tag";
		private const string ClanDescriptionField = "description";
		private const string ClanRankField = "rank";
		private const string ClanGroupField = "group_id";
		private const string ClanConfirmField = "confirm";

		private static readonly Dictionary<string, (string Key, bool Success)> s_clanAnswers = new(StringComparer.Ordinal)
		{
			["created"] = ("Clan.Done.Created", true),
			["saved"] = ("Clan.Done.Saved", true),
			["invited"] = ("Clan.Done.Invited", true),
			["revoked"] = ("Clan.Done.Revoked", true),
			["removed"] = ("Clan.Done.Removed", true),
			["promoted"] = ("Clan.Done.Promoted", true),
			["demoted"] = ("Clan.Done.Demoted", true),
			["transferred"] = ("Clan.Done.Transferred", true),
			["left"] = ("Clan.Done.Left", true),
			["disbanded"] = ("Clan.Done.Disbanded", true),
			["joined"] = ("Clan.Done.Joined", true),
			["declined"] = ("Clan.Done.Declined", true),
			["name_invalid"] = ("Clan.Error.NameInvalid", false),
			["name_reserved"] = ("Clan.Error.NameReserved", false),
			["description_invalid"] = ("Clan.Error.DescriptionInvalid", false),
			["tag_invalid"] = ("Clan.Error.TagInvalid", false),
			["tag_taken"] = ("Clan.Error.TagTaken", false),
			["tag_reserved"] = ("Clan.Error.TagReserved", false),
			["too_new"] = ("Clan.Error.TooNew", false),
			["not_allowed"] = ("Clan.Error.NotAllowed", false),
			["restricted"] = ("Clan.Error.Restricted", false),
			["already"] = ("Clan.Error.Already", false),
			["full"] = ("Clan.Error.Full", false),
			["invite_limit"] = ("Clan.Error.InviteLimit", false),
			["not_friends"] = ("Clan.Error.NotFriends", false),
			["blocked"] = ("Clan.Error.Blocked", false),
			["invite_gone"] = ("Clan.Error.InviteGone", false),
			["confirm"] = ("Clan.Error.Confirm", false),
			["gone"] = ("Clan.Error.Gone", false),
			["toomany"] = ("Social.Error.TooMany", false),
			["failed"] = ("Clan.Error.Failed", false)
		};

		// A rank or membership refusal reads as gone because the page is out of date
		internal static string ClanAnswerOf(string? code, string? field = null) => code switch
		{
			ErrorCodes.ClanTagInvalid => "tag_invalid",
			ErrorCodes.ClanTagTaken => "tag_taken",
			ErrorCodes.ClanTagReserved => "tag_reserved",
			ErrorCodes.ClanAccountTooNew => "too_new",
			ErrorCodes.ClanAlreadyMember => "already",
			ErrorCodes.ClanInviteNotFriends => "not_friends",
			ErrorCodes.SocialBlocked => "blocked",
			ErrorCodes.GroupFull => "full",
			ErrorCodes.GroupInviteLimit => "invite_limit",
			ErrorCodes.GroupInviteMissing => "invite_gone",
			ErrorCodes.NameReserved => "name_reserved",
			ErrorCodes.Forbidden => "not_allowed",
			ErrorCodes.ChatMuted or ErrorCodes.ModerationBanned => "restricted",
			ErrorCodes.InvalidArgument => field switch
			{
				"name" => "name_invalid",
				"description" => "description_invalid",
				_ => "gone"
			},
			ErrorCodes.GroupNotOwner or ErrorCodes.GroupNotOfficer or ErrorCodes.GroupNotMember or ErrorCodes.NotFound => "gone",
			_ => "failed"
		};

		private static string ClanAnswerOf<T>(Result<T> result) where T : class => ClanAnswerOf(result.Code, InvalidField(result.Params));

		// Result.Invalid names its field in the params as { field = "..." }
		private static string? InvalidField(object? parameters)
			=> parameters?.GetType().GetProperty("Field")?.GetValue(parameters) as string;

		private string? ClanMessage(string? code)
		{
			if (code == null || !s_clanAnswers.TryGetValue(code, out (string Key, bool Success) answer))
			{
				return null;
			}
			return code switch
			{
				"tag_invalid" => T(answer.Key, Database.GroupStore.TagMinLength, Database.GroupStore.TagMaxLength),
				"too_new" => T(answer.Key, GroupRules.ClanMinAccountAgeDays),
				"invite_limit" => T(answer.Key, GroupRules.ClanMaxOpenInvites),
				"toomany" => T(answer.Key),
				_ => T(answer.Key)
			};
		}

		private GroupCaller ClanCaller(User user)
			=> new(user.ID, new Database.ModerationActor { Kind = AuditActorKinds.User, UserID = user.ID, Name = $"user:{user.ID}", Source = ModerationSources.Api }, Manage: false);

		private static async Task<long?> ClanOfAsync(AppDbContext db, long userID)
			=> await db.ChatGroupMembers.AsNoTracking().Where(m => m.UserID == userID && m.ClanSlot == true).Select(m => (long?)m.GroupID).FirstOrDefaultAsync();

		private async Task<long?> MyClanAsync(User user)
		{
			await using AppDbContext db = await Db.CreateDbContextAsync();
			return await ClanOfAsync(db, user.ID);
		}

		private static bool TryId(string? text, out long id) => Int64.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

		// An empty field is null so ClanActions sees it as missing
		private static string? Typed(string? text) => String.IsNullOrEmpty(text) ? null : text;

		private async Task<IActionResult> ClanPost(Func<User, Task<string>> act)
		{
			if (!await ValidForm())
			{
				return Expired();
			}
			(User? user, IActionResult? redirect) = await SocialUser(ClanPath);
			if (user == null)
			{
				return redirect!;
			}
			string answer = await act(user);
			return answer == "toomany" ? await ClanView(429, user, answer, null) : LocalRedirect($"{ClanPath}?{AnswerField}={answer}");
		}

		private Task<IActionResult> ClanMemberPost(string? id, Func<User, long, long, Task<Result<Empty>>> act, string done)
			=> ClanPost(async user =>
			{
				if (!TryId(id, out long target))
				{
					return "gone";
				}
				long? clan = await MyClanAsync(user);
				if (clan == null)
				{
					return "gone";
				}
				Result<Empty> result = await act(user, clan.Value, target);
				return result.Ok ? done : ClanAnswerOf(result);
			});

		[HttpGet("~" + ClanPath)]
		public async Task<IActionResult> ClanPage([FromQuery(Name = AnswerField)] string? answer)
		{
			(User? user, IActionResult? redirect) = await SocialUser(ClanPath);
			return user == null ? redirect! : await ClanView(200, user, answer, null);
		}

		[HttpPost("~" + ClanPath + "/create")]
		public async Task<IActionResult> ClanCreate([FromForm(Name = ClanNameField)] string? name, [FromForm(Name = ClanTagField)] string? tag, [FromForm(Name = ClanDescriptionField)] string? description)
		{
			if (!await ValidForm())
			{
				return Expired();
			}
			(User? user, IActionResult? redirect) = await SocialUser(ClanPath);
			if (user == null)
			{
				return redirect!;
			}
			var typed = new ClanForm(name ?? String.Empty, tag ?? String.Empty, description ?? String.Empty);
			if (!SocialTryConsume(user))
			{
				return await ClanView(429, user, "toomany", typed);
			}
			Result<CreateGroupResponse> result = await ClanActions.CreateAsync(Db, ClanCaller(user), new CreateGroupRequest { Kind = GroupKind.Clan, Name = name ?? String.Empty, Tag = tag, Description = Typed(description) });
			return result.Ok ? LocalRedirect($"{ClanPath}?{AnswerField}=created") : await ClanView(422, user, ClanAnswerOf(result), typed);
		}

		// An empty description clears it
		[HttpPost("~" + ClanPath + "/edit")]
		public async Task<IActionResult> ClanEdit([FromForm(Name = ClanNameField)] string? name, [FromForm(Name = ClanTagField)] string? tag, [FromForm(Name = ClanDescriptionField)] string? description)
		{
			if (!await ValidForm())
			{
				return Expired();
			}
			(User? user, IActionResult? redirect) = await SocialUser(ClanPath);
			if (user == null)
			{
				return redirect!;
			}
			var typed = new ClanForm(name ?? String.Empty, tag ?? String.Empty, description ?? String.Empty);
			if (!SocialTryConsume(user))
			{
				return await ClanView(429, user, "toomany", typed);
			}
			Database.GroupInfo? clan;
			await using (AppDbContext db = await Db.CreateDbContextAsync())
			{
				long? clanID = await ClanOfAsync(db, user.ID);
				clan = clanID == null ? null : await Database.Chat.GetGroup(db, clanID.Value);
			}
			if (clan == null)
			{
				return LocalRedirect($"{ClanPath}?{AnswerField}=gone");
			}
			// a name or tag left as it is goes unsent, so a tag staff once gave the clan is not checked again
			var request = new UpdateClanRequest
			{
				Name = name == clan.Group.Name ? null : Typed(name),
				Tag = tag == clan.Group.Tag ? null : Typed(tag),
				Description = new Optional<string?>(description ?? String.Empty)
			};
			Result<Empty> result = await ClanActions.UpdateAsync(Db, ClanCaller(user), clan.Group.ID, request);
			return result.Ok ? LocalRedirect($"{ClanPath}?{AnswerField}=saved") : await ClanView(422, user, ClanAnswerOf(result), typed);
		}

		// The form lists friends only and ClanActions checks again
		[HttpPost("~" + ClanPath + "/invite")]
		public Task<IActionResult> ClanInvite([FromForm(Name = UserField)] string? id) => ClanPost(async user =>
		{
			if (!SocialTryConsume(user))
			{
				return "toomany";
			}
			if (!TryId(id, out long target))
			{
				return "gone";
			}
			long? clan = await MyClanAsync(user);
			if (clan == null)
			{
				return "gone";
			}
			Result<Empty> result = await ClanActions.InviteAsync(Db, ClanCaller(user), clan.Value, new AddGroupMembersRequest { UserIds = [target] });
			return result.Ok ? "invited" : ClanAnswerOf(result);
		});

		[HttpPost("~" + ClanPath + "/revoke")]
		public Task<IActionResult> ClanRevoke([FromForm(Name = UserField)] string? id)
			=> ClanMemberPost(id, (user, clan, target) => ClanActions.RevokeInviteAsync(Db, ClanCaller(user), clan, target), "revoked");

		[HttpPost("~" + ClanPath + "/remove")]
		public Task<IActionResult> ClanRemove([FromForm(Name = UserField)] string? id)
			=> ClanMemberPost(id, async (user, clan, target) => target == user.ID ? Result.Invalid("user_id") : await GroupActions.RemoveMemberAsync(Db, ClanCaller(user), clan, target), "removed");

		[HttpPost("~" + ClanPath + "/rank")]
		public Task<IActionResult> ClanRank([FromForm(Name = UserField)] string? id, [FromForm(Name = ClanRankField)] string? rank)
		{
			GroupRank? wanted = rank switch
			{
				"officer" => GroupRank.Officer,
				"member" => GroupRank.Member,
				_ => null
			};
			return ClanMemberPost(id, (user, clan, target) => wanted == null ? Task.FromResult<Result<Empty>>(Result.Invalid("rank")) : ClanActions.SetRankAsync(Db, ClanCaller(user), clan, target, new SetRankRequest { Rank = wanted }),
				wanted == GroupRank.Officer ? "promoted" : "demoted");
		}

		[HttpPost("~" + ClanPath + "/owner")]
		public Task<IActionResult> ClanTransfer([FromForm(Name = UserField)] string? id)
			=> ClanMemberPost(id, (user, clan, target) => ClanActions.TransferAsync(Db, ClanCaller(user), clan, new TransferOwnerRequest { UserId = target }), "transferred");

		// Leaving as the owner hands the clan to the oldest officer, else the oldest member, and the last one out ends it
		[HttpPost("~" + ClanPath + "/leave")]
		public Task<IActionResult> ClanLeave() => ClanPost(async user =>
		{
			long? clan = await MyClanAsync(user);
			if (clan == null)
			{
				return "gone";
			}
			Result<Empty> result = await GroupActions.RemoveMemberAsync(Db, ClanCaller(user), clan.Value, user.ID);
			return result.Ok ? "left" : ClanAnswerOf(result);
		});

		[HttpPost("~" + ClanPath + "/disband")]
		public Task<IActionResult> ClanDisband([FromForm(Name = ClanConfirmField)] string? confirm) => ClanPost(async user =>
		{
			if (confirm != "1")
			{
				return "confirm";
			}
			long? clan = await MyClanAsync(user);
			if (clan == null)
			{
				return "gone";
			}
			Result<Empty> result = await ClanActions.DisbandAsync(Db, ClanCaller(user), clan.Value);
			return result.Ok ? "disbanded" : ClanAnswerOf(result);
		});

		[HttpPost("~" + ClanPath + "/accept")]
		public Task<IActionResult> ClanAccept([FromForm(Name = ClanGroupField)] string? id) => ClanPost(async user =>
		{
			if (!TryId(id, out long clan))
			{
				return "invite_gone";
			}
			Result<Empty> result = await ClanActions.AcceptInviteAsync(Db, ClanCaller(user), clan);
			return result.Ok ? "joined" : ClanAnswerOf(result);
		});

		[HttpPost("~" + ClanPath + "/decline")]
		public Task<IActionResult> ClanDecline([FromForm(Name = ClanGroupField)] string? id) => ClanPost(async user =>
		{
			if (!TryId(id, out long clan))
			{
				return "invite_gone";
			}
			Result<Empty> result = await ClanActions.DeclineInviteAsync(Db, ClanCaller(user), clan);
			return result.Ok ? "declined" : ClanAnswerOf(result);
		});

		private sealed record ClanForm(string Name, string Tag, string Description);

		private sealed record ClanMemberRow(long UserID, GroupRank Rank, DateTime JoinedAt);

		private string ClanRankText(GroupRank rank) => T(rank switch
		{
			GroupRank.Owner => "Clan.Rank.Owner",
			GroupRank.Officer => "Clan.Rank.Officer",
			_ => "Clan.Rank.Member"
		});

		private static string ClanTag(string? tag) => "[" + tag + "]";

		private string ClanFields(string idPrefix, ClanForm? values, bool tagRequired)
		{
			string Encode(string? text) => WebUtility.HtmlEncode(text ?? String.Empty);
			var form = new StringBuilder();
			form.Append(PortalLook.Field(idPrefix + "-name", T("Clan.Field.Name"),
				$"type=\"text\" name=\"{ClanNameField}\" maxlength=\"{Database.Chat.MaximumGroupNameLength}\" autocomplete=\"off\" required", values?.Name, hint: Encode(T("Clan.Field.NameHint", Database.Chat.MaximumGroupNameLength))));
			form.Append(PortalLook.Field(idPrefix + "-tag", T("Clan.Field.Tag"),
				$"type=\"text\" name=\"{ClanTagField}\" minlength=\"{Database.GroupStore.TagMinLength}\" maxlength=\"{Database.GroupStore.TagMaxLength}\" autocomplete=\"off\" autocapitalize=\"off\" spellcheck=\"false\" dir=\"ltr\"{(tagRequired ? " required" : String.Empty)}",
				values?.Tag, hint: Encode(T("Clan.Field.TagHint", Database.GroupStore.TagMinLength, Database.GroupStore.TagMaxLength))));
			string id = idPrefix + "-description";
			form.Append(CultureInfo.InvariantCulture, $"<div class=\"gp-field\"><label for=\"{id}\" class=\"gp-label\">{Encode(T("Clan.Field.Description"))}</label>"
				+ $"<textarea id=\"{id}\" class=\"gp-input gp-textarea\" name=\"{ClanDescriptionField}\" rows=\"3\" maxlength=\"{Database.GroupStore.DescriptionMaxLength}\" aria-describedby=\"{id}-hint\">{Encode(values?.Description)}</textarea>"
				+ $"<p id=\"{id}-hint\" class=\"gp-hint\">{Encode(T("Clan.Field.DescriptionHint", Database.GroupStore.DescriptionMaxLength))}</p></div>");
			return form.ToString();
		}

		private string ClanGroupForm(string action, long groupID, string button)
			=> $"{PostForm(action, "gp-inline")}{Hidden(ClanGroupField, groupID.ToString(CultureInfo.InvariantCulture))}{button}</form>";

		private string ClanRankForm(long userID, string rank, string text, string icon)
			=> $"{PostForm(ClanPath + "/rank", "gp-inline")}{Hidden(UserField, userID.ToString(CultureInfo.InvariantCulture))}{Hidden(ClanRankField, rank)}{PortalLook.MenuItem(text, icon)}</form>";

		private async Task<ContentResult> ClanView(int status, User user, string? code, ClanForm? typed)
		{
			string? message = ClanMessage(code);
			bool success = code != null && s_clanAnswers.TryGetValue(code, out (string Key, bool Success) known) && known.Success;
			DateTime now = DateTime.UtcNow;

			Database.GroupInfo? clan = null;
			List<ClanMemberRow> members = new();
			List<ChatGroupInvite> sent = new();
			List<Database.GroupStore.OpenInvite> received = new();
			List<long> invitable = new();
			Dictionary<long, (string Name, int Tag)> names;
			await using (AppDbContext db = await Db.CreateDbContextAsync())
			{
				long? clanID = await ClanOfAsync(db, user.ID);
				clan = clanID == null ? null : await Database.Chat.GetGroup(db, clanID.Value);
				List<long> everyone = new();
				if (clan != null)
				{
					members = (await db.ChatGroupMembers.AsNoTracking().Where(m => m.GroupID == clan.Group.ID).OrderBy(m => m.ID).ToListAsync())
						.Select(m => new ClanMemberRow(m.UserID, m.Rank, m.JoinedAt)).ToList();
					everyone.AddRange(members.Select(m => m.UserID));
					if (GroupRules.CanInvite(clan.RankOf(user.ID)))
					{
						sent = await db.ChatGroupInvites.AsNoTracking().Where(i => i.GroupID == clan.Group.ID && i.ExpiresAt > now).OrderBy(i => i.CreatedAt).ToListAsync();
						everyone.AddRange(sent.Select(i => i.UserID));
						HashSet<long> friends = await Database.Social.GetFriends(db, user.ID);
						HashSet<long> blocked = await RealtimeHub.BlockedEitherWayAsync(db, user.ID);
						HashSet<long> inAClan = await Database.GroupStore.UsersInAClan(db, friends);
						HashSet<long> invited = sent.Select(i => i.UserID).ToHashSet();
						invitable = friends.Where(f => !blocked.Contains(f) && !inAClan.Contains(f) && !invited.Contains(f)).ToList();
						everyone.AddRange(invitable);
					}
				}
				else
				{
					received = await Database.GroupStore.GetInvitesOf(db, user.ID, now);
					everyone.AddRange(received.Select(r => r.Invite.InvitedBy));
				}
				names = await Database.DisplayNames.GetBulk(db, everyone.Distinct().ToList());
			}

			var body = new StringBuilder();
			body.Append(PortalLook.Intro(T("Clan.Intro")));
			if (message != null)
			{
				body.Append(PortalLook.Alert(message, success));
			}

			if (clan == null)
			{
				AppendClanInvites(body, received, names);
				AppendClanCreate(body, user, typed);
			}
			else
			{
				AppendClan(body, user, clan, members, sent, invitable, names, typed);
			}

			return await AccountDocument(status, user, T("Clan.Title"), ClanPath, body.ToString());
		}

		private void AppendClanInvites(StringBuilder body, List<Database.GroupStore.OpenInvite> received, Dictionary<long, (string Name, int Tag)> names)
		{
			List<string> rows = new();
			foreach (Database.GroupStore.OpenInvite invite in received.OrderByDescending(i => i.Invite.CreatedAt))
			{
				string by = names.TryGetValue(invite.Invite.InvitedBy, out (string Name, int Tag) inviter) ? Database.DisplayNames.Format(inviter.Name, inviter.Tag) : T("Clan.Invite.Someone");
				string meta = WebUtility.HtmlEncode(T("Clan.Invite.Meta", by, Day(invite.Invite.ExpiresAt)));
				string actions = ClanGroupForm(ClanPath + "/accept", invite.Group.ID, PortalLook.ActionButton(T("Clan.Invite.Accept"), "primary"))
					+ ClanGroupForm(ClanPath + "/decline", invite.Group.ID, PortalLook.ActionButton(T("Clan.Invite.Decline"), "ghost"));
				rows.Add(PortalLook.Person(invite.Group.Name ?? String.Empty, " " + ClanTag(invite.Group.Tag), meta, actions));
			}
			body.Append(PortalLook.Card(T("Clan.Invites.Title"), T("Clan.Invites.Description", rows.Count),
				rows.Count == 0 ? PortalLook.Empty("inbox", T("Clan.Invites.EmptyTitle"), T("Clan.Invites.EmptyBody"), small: true) : PortalLook.People(rows)));
		}

		private void AppendClanCreate(StringBuilder body, User user, ClanForm? typed)
		{
			if (!StaffRoles.HasPermission(user.ID, Permissions.ClansCreate))
			{
				body.Append(PortalLook.Card(T("Clan.Create.Title"), T("Clan.Create.Description", GroupRules.ClanMinAccountAgeDays),
					PortalLook.Empty("shield", T("Clan.Create.ClosedTitle"), T("Clan.Create.ClosedBody"), small: true)));
				return;
			}
			body.Append(PostForm(ClanPath + "/create", "gp-form"));
			body.Append(PortalLook.Card(T("Clan.Create.Title"), T("Clan.Create.Description", GroupRules.ClanMinAccountAgeDays), ClanFields("clan-new", typed, tagRequired: true),
				PortalLook.Submit(T("Clan.Create.Submit"), narrow: true, icon: "plus")));
			body.Append("</form>");
		}

		private void AppendClan(StringBuilder body, User user, Database.GroupInfo clan, List<ClanMemberRow> members, List<ChatGroupInvite> sent, List<long> invitable,
			Dictionary<long, (string Name, int Tag)> names, ClanForm? typed)
		{
			GroupRank mine = clan.RankOf(user.ID);
			int limit = GroupRules.MemberLimitOf(clan.Group);

			var about = new StringBuilder();
			about.Append(PortalLook.Row(T("Clan.Field.Name"), $"<bdi>{WebUtility.HtmlEncode(clan.Group.Name)}</bdi>"));
			about.Append(PortalLook.Row(T("Clan.Field.Tag"), $"<bdi dir=\"ltr\">{WebUtility.HtmlEncode(ClanTag(clan.Group.Tag))}</bdi>"));
			if (!String.IsNullOrEmpty(clan.Group.Description))
			{
				about.Append(PortalLook.Row(T("Clan.Field.Description"), $"<bdi>{WebUtility.HtmlEncode(clan.Group.Description)}</bdi>"));
			}
			about.Append(PortalLook.Row(T("Clan.YourRank"), PortalLook.Badge(ClanRankText(mine))));
			about.Append(PortalLook.Row(T("Clan.Founded"), WebUtility.HtmlEncode(Day(clan.Group.CreatedAt))));
			string leaveHint = mine == GroupRank.Owner ? T(members.Count > 1 ? "Clan.Leave.OwnerHint" : "Clan.Leave.LastHint") : T("Clan.Leave.Hint");
			string leave = $"{PostForm(ClanPath + "/leave", "gp-inline")}{PortalLook.ActionButton(T("Clan.Leave"), "outline", "log-out")}</form><p class=\"gp-hint\">{WebUtility.HtmlEncode(leaveHint)}</p>";
			body.Append(PortalLook.Card(T("Clan.About.Title"), T("Clan.About.Description"), about.ToString(), leave));

			List<string> rows = new();
			foreach (ClanMemberRow member in members.Where(m => names.ContainsKey(m.UserID)).OrderByDescending(m => m.Rank).ThenBy(m => names[m.UserID].Name, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.UserID))
			{
				(string name, int tag) = names[member.UserID];
				string meta = PortalLook.Badge(ClanRankText(member.Rank), muted: member.Rank == GroupRank.Member)
					+ (member.JoinedAt > DateTime.UnixEpoch ? " " + WebUtility.HtmlEncode(T("Clan.Member.Joined", Day(member.JoinedAt))) : String.Empty);
				var menu = new StringBuilder();
				if (member.UserID != user.ID)
				{
					if (GroupRules.CanSetRank(mine, member.Rank))
					{
						menu.Append(member.Rank == GroupRank.Officer
							? ClanRankForm(member.UserID, "member", T("Clan.Member.Demote"), "chevron-down")
							: ClanRankForm(member.UserID, "officer", T("Clan.Member.Promote"), "chevron-up"));
						menu.Append(RowForm(ClanPath + "/owner", member.UserID, PortalLook.MenuItem(T("Clan.Member.MakeOwner"), "crown")));
					}
					if (GroupRules.CanKick(mine, member.Rank))
					{
						menu.Append(RowForm(ClanPath + "/remove", member.UserID, PortalLook.MenuItem(T("Clan.Member.Remove"), "user-x")));
					}
				}
				string actions = menu.Length == 0 ? String.Empty : PortalLook.MoreMenu(T("Clan.Member.More", Database.DisplayNames.Format(name, tag)), menu.ToString());
				rows.Add(PortalLook.Person(name, "#" + Database.DisplayNames.FormatTag(tag), meta, actions));
			}
			string membersNote = mine == GroupRank.Owner ? T("Clan.Members.OwnerNote") : mine == GroupRank.Officer ? T("Clan.Members.OfficerNote") : T("Clan.Members.MemberNote");
			body.Append(PortalLook.Card(T("Clan.Members.Title"), T("Clan.Members.Description", members.Count, limit),
				PortalLook.People(rows) + $"<p class=\"gp-hint gp-note\">{WebUtility.HtmlEncode(membersNote)}</p>"));

			if (GroupRules.CanInvite(mine))
			{
				AppendClanInviteForm(body, members.Count, limit, sent, invitable, names);
			}

			if (mine == GroupRank.Owner)
			{
				body.Append(PostForm(ClanPath + "/edit", "gp-form"));
				body.Append(PortalLook.Card(T("Clan.Edit.Title"), T("Clan.Edit.Description"),
					ClanFields("clan-edit", typed ?? new ClanForm(clan.Group.Name ?? String.Empty, clan.Group.Tag ?? String.Empty, clan.Group.Description ?? String.Empty), tagRequired: true),
					PortalLook.Submit(T("Clan.Edit.Submit"), narrow: true)));
				body.Append("</form>");

				string confirm = $"<label class=\"gp-check\"><input type=\"checkbox\" name=\"{ClanConfirmField}\" value=\"1\" required><span class=\"gp-check-text\">{WebUtility.HtmlEncode(T("Clan.Disband.Confirm"))}</span></label>";
				body.Append(PostForm(ClanPath + "/disband", "gp-form"));
				body.Append(PortalLook.Card(T("Clan.Disband.Title"), T("Clan.Disband.Description"), confirm, PortalLook.ActionButton(T("Clan.Disband.Submit"), "outline", "trash-2")));
				body.Append("</form>");
			}
		}

		private void AppendClanInviteForm(StringBuilder body, int memberCount, int limit, List<ChatGroupInvite> sent, List<long> invitable, Dictionary<long, (string Name, int Tag)> names)
		{
			var content = new StringBuilder();
			List<long> choices = invitable.Where(names.ContainsKey).OrderBy(id => names[id].Name, StringComparer.OrdinalIgnoreCase).ThenBy(id => id).ToList();
			if (memberCount >= limit)
			{
				content.Append(PortalLook.Muted(WebUtility.HtmlEncode(T("Clan.Error.Full"))));
			}
			else if (choices.Count == 0)
			{
				content.Append(PortalLook.Empty("users", T("Clan.Invite.NoFriendsTitle"), T("Clan.Invite.NoFriendsBody"), small: true));
			}
			else
			{
				content.Append(PostForm(ClanPath + "/invite", "gp-add"));
				content.Append(CultureInfo.InvariantCulture, $"<div class=\"gp-field\"><label for=\"clan-invite\" class=\"gp-label\">{WebUtility.HtmlEncode(T("Clan.Invite.Friend"))}</label>");
				content.Append(CultureInfo.InvariantCulture, $"<select id=\"clan-invite\" class=\"gp-input\" name=\"{UserField}\" aria-describedby=\"clan-invite-hint\" required>");
				foreach (long id in choices)
				{
					(string name, int tag) = names[id];
					content.Append(CultureInfo.InvariantCulture, $"<option value=\"{id.ToString(CultureInfo.InvariantCulture)}\">{WebUtility.HtmlEncode(Database.DisplayNames.Format(name, tag))}</option>");
				}
				content.Append("</select></div>");
				content.Append(PortalLook.ActionButton(T("Clan.Invite.Submit")));
				content.Append(CultureInfo.InvariantCulture, $"<p id=\"clan-invite-hint\" class=\"gp-hint\">{WebUtility.HtmlEncode(T("Clan.Invite.Hint"))}</p></form>");
			}

			List<string> rows = new();
			foreach (ChatGroupInvite invite in sent.Where(i => names.ContainsKey(i.UserID)))
			{
				(string name, int tag) = names[invite.UserID];
				rows.Add(PortalLook.Person(name, "#" + Database.DisplayNames.FormatTag(tag), WebUtility.HtmlEncode(T("Clan.Invite.Expires", Day(invite.ExpiresAt))),
					RowForm(ClanPath + "/revoke", invite.UserID, PortalLook.ActionButton(T("Clan.Invite.Revoke"), "ghost"))));
			}
			if (rows.Count > 0)
			{
				content.Append(PortalLook.People(rows));
			}
			body.Append(PortalLook.Card(T("Clan.Invite.Title"), T("Clan.Invite.Description", rows.Count, GroupRules.ClanMaxOpenInvites), content.ToString()));
		}
	}
}
