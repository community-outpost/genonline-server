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

using System.Reflection;
using GenOnlineService.OpenApi;
using GenOnlineService.Portal.Client;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;

namespace GenOnlineService.Tests
{
	public class PortalPagesTests
	{
		private static PortalSessionInfo Holding(params string[] permissions) => new() { Staff = permissions.Length > 0, Permissions = permissions };

		private static string ClientFile(params string[] path)
		{
			DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GenServices.sln")))
			{
				dir = dir.Parent;
			}
			Assert.NotNull(dir);
			// The sources are stored with LF and checked out with CRLF on Windows
			return File.ReadAllText(Path.Combine(new[] { dir!.FullName, "GenOnlineService.Portal.Client" }.Concat(path).ToArray())).Replace("\r\n", "\n");
		}

		[Fact]
		public void TheWatchlistOpensForTheWarnPermissionAlone()
		{
			Assert.True(PortalPages.Watchlist.Allows(Holding(PermissionNames.ModerationWarn)));
			Assert.False(PortalPages.Watchlist.Allows(Holding(PermissionNames.ChatLogs)));
		}

		[Fact]
		public void TheCaseQueueOpensForAnAntiCheatReviewerAndNotForOtherStaff()
		{
			Assert.True(PortalPages.Cases.Allows(Holding(PermissionNames.AnticheatReview)));
			Assert.False(PortalPages.Cases.Allows(Holding(PermissionNames.AuditRead)));
		}

		[Fact]
		public void ThePlayerPagesNeedAPlayerRecordsPermission()
		{
			Assert.True(PortalPages.Players.Allows(Holding(PermissionNames.AppealsReview)));
			Assert.True(PortalPages.Matches.Allows(Holding(PermissionNames.ModerationBan)));
			Assert.False(PortalPages.Players.Allows(Holding(PermissionNames.ChannelsManage)));
			Assert.False(PortalPages.Matches.Allows(Holding(PermissionNames.ChannelsManage)));
		}

		[Fact]
		public void APageWithoutAPermissionOpensForAnyStaffMemberOnly()
		{
			Assert.True(PortalPages.Leaderboards.Allows(Holding(PermissionNames.ChannelsManage)));
			Assert.False(PortalPages.Leaderboards.Allows(Holding()));
		}

		[Fact]
		public void EverySidebarEntryAndPageGateReadTheOneDefinition()
		{
			string layout = ClientFile("Layout", "PortalLayout.razor");
			foreach (PortalPage page in PortalPages.All)
			{
				// the inbox lists the cases and the appeals
				if (page.InSidebar)
				{
					Assert.Contains($"PortalPages.{page.Name}.Route", layout);
				}
				// the overview opens for any staff member through the layout itself
				if (page.Permission.Length > 0 && page.InSidebar)
				{
					Assert.Contains($"PortalPages.{page.Name}.Allows(", layout);
				}
				if (page.Name != nameof(PortalPages.Overview))
				{
					Assert.Contains($"PortalPages.{page.Name}.Allows(", ClientFile("Pages", page.Name + ".razor"));
				}
			}
		}

		// Investigate, Cases and Appeals are a search mode and inbox types, only their old addresses remain and the sidebar has no entry
		[Fact]
		public void TheOldAddressesRedirectAndTheSidebarHasNoEntryForThem()
		{
			string moved = ClientFile("Pages", "Moved.razor");
			foreach (string route in new[] { "/admin/investigate", "/admin/cases", "/admin/appeals", "/admin/live/{Id:long}", "/admin/players/{Id:long}/case" })
			{
				Assert.Contains($"@page \"{route}\"", moved);
			}
			foreach (string page in new[] { "Cases", "Appeals", "Investigate", "Live", "Case", "Lobby" })
			{
				string source = ClientFile("Pages", page + ".razor");
				foreach (string old in new[] { "@page \"/admin/investigate\"", "@page \"/admin/cases\"", "@page \"/admin/appeals\"", "@page \"/admin/live/{Id:long}\"", "@page \"/admin/players/{Id:long}/case\"" })
				{
					Assert.DoesNotContain(old, source);
				}
			}
			Assert.False(PortalPages.Cases.InSidebar);
			Assert.False(PortalPages.Appeals.InSidebar);
			Assert.False(PortalPages.Investigate.InSidebar);
			Assert.Equal("/admin/players?by=device&kind=ip&value=10.0.0.1", PortalRoutes.InvestigateOf("ip", "10.0.0.1"));
			Assert.Equal("/admin/lobbies/7", PortalRoutes.LobbyPage(7));
		}

		[Fact]
		public void TheInboxListsOnlyTheKindsOfItsPageDefinitions()
		{
			string inbox = ClientFile("Pages", "Inbox.razor");
			foreach (string name in new[] { nameof(PortalPages.Cases), nameof(PortalPages.Appeals) })
			{
				Assert.Contains($"PortalPages.{name}.Allows(", inbox);
			}
			Assert.Equal(PortalPages.Cases.Permission + "|" + PortalPages.Appeals.Permission, PortalPages.Inbox.Permission);
		}

		[Fact]
		public void EveryPageDefinitionResolvesFromItsOwnPathForTheBreadcrumb()
		{
			foreach (PortalPage page in PortalPages.All.Where(p => p != PortalPages.Overview))
			{
				Assert.Equal(page, PortalPages.ByPath(page.Route));
				Assert.Equal(page, PortalPages.ByPath(page.Route + "/5"));
			}
		}

		// The player hub lists the chat and rule hit tabs only for the people those pages open for
		[Fact]
		public void ThePlayerPageShowsTheChatAndRuleHitTabsByTheirPageDefinitions()
		{
			string player = ClientFile("Pages", "Player.razor");
			Assert.Contains("PortalPages.ChatLogs.Allows(Session))\n            {\n                <BbTabsTrigger Value=\"chat\"", player);
			Assert.Contains("PortalPages.RuleMatches.Allows(Session))\n            {\n                <BbTabsTrigger Value=\"hits\"", player);
		}

		// A detail page opens for exactly the people its list page opens for
		[Theory]
		[InlineData("Case", "Cases")]
		[InlineData("Clan", "Clans")]
		[InlineData("Role", "Roles")]
		[InlineData("Rule", "Rules")]
		[InlineData("Integration", "Integrations")]
		[InlineData("FeedbackReport", "Feedback")]
		[InlineData("Player", "Players")]
		[InlineData("Match", "Matches")]
		[InlineData("Lobby", "Live")]
		public void ADetailPageReadsTheDefinitionOfItsParent(string detail, string parent)
		{
			Assert.Contains($"PortalPages.{parent}.Allows(", ClientFile("Pages", detail + ".razor"));
		}

		// Each entry maps to the endpoints of the main data of its page. Where the page asks for more than the host does, the client set must lie inside the host set
		private static readonly Dictionary<string, (string Verb, string Template)[]> s_mainData = new()
		{
			[nameof(PortalPages.Live)] = [("GET", "~/api/v1/admin/lobbies"), ("GET", "~/api/v1/admin/realtime"), ("GET", "~/api/v1/admin/rooms/live")],
			[nameof(PortalPages.StaffChat)] = [("GET", "~/api/v1/admin/webchat/rooms")],
			[nameof(PortalPages.Inbox)] = [("GET", "~/api/v1/admin/cases"), ("GET", "~/api/v1/appeals"), ("GET", "~/api/v1/rules/matches")],
			[nameof(PortalPages.Cases)] = [("GET", "~/api/v1/admin/cases")],
			[nameof(PortalPages.Watchlist)] = [("GET", "~/api/v1/admin/watchlist")],
			[nameof(PortalPages.Appeals)] = [("GET", "~/api/v1/appeals")],
			[nameof(PortalPages.ChatLogs)] = [("GET", "~/api/v1/admin/chat")],
			[nameof(PortalPages.TextRules)] = [("GET", "~/api/v1/text_rules/terms")],
			[nameof(PortalPages.Offences)] = [("GET", "~/api/v1/offences")],
			[nameof(PortalPages.ModeratorStats)] = [("GET", "~/api/v1/admin/moderation/stats")],
			[nameof(PortalPages.Players)] = [("GET", "~/api/v1/players/search")],
			[nameof(PortalPages.Matches)] = [("GET", "~/api/v1/matches/search")],
			[nameof(PortalPages.Investigate)] = [("GET", "~/api/v1/admin/investigate")],
			[nameof(PortalPages.Rules)] = [("GET", "~/api/v1/rules")],
			[nameof(PortalPages.RuleMatches)] = [("GET", "~/api/v1/rules/matches")],
			[nameof(PortalPages.Announcements)] = [("POST", "~/api/v1/announcements")],
			[nameof(PortalPages.Settings)] = [("GET", "~/api/v1/application/settings")],
			[nameof(PortalPages.Rooms)] = [("GET", "~/api/v1/admin/rooms")],
			[nameof(PortalPages.Community)] = [("POST", "~/api/v1/announcements"), ("GET", "~/api/v1/application/settings"), ("GET", "~/api/v1/admin/rooms")],
			[nameof(PortalPages.ModerationRules)] = [("GET", "~/api/v1/rules"), ("GET", "~/api/v1/text_rules/terms"), ("GET", "~/api/v1/offences")],
			[nameof(PortalPages.Clans)] = [("GET", "~/api/v1/admin/clans")],
			[nameof(PortalPages.Config)] = [("GET", "~/api/v1/flags")],
			[nameof(PortalPages.Playlists)] = [("GET", "~/api/v1/admin/playlists")],
			[nameof(PortalPages.Feedback)] = [("GET", "~/api/v1/feedback_reports")],
			[nameof(PortalPages.Roles)] = [("GET", "~/api/v1/roles")],
			[nameof(PortalPages.Integrations)] = [("GET", "~/api/v1/service_accounts")],
			[nameof(PortalPages.Audit)] = [("GET", "~/api/v1/audit_events")],
			[nameof(PortalPages.Overview)] = [("GET", "~/api/v1/admin/overview")],
			[nameof(PortalPages.Leaderboards)] = [("GET", "~/api/v1/leaderboards/{id}")]
		};

		// The offences list is open to every moderator and the players list to any staff member, while their pages manage or open player records
		private static readonly HashSet<string> s_stricterThanTheHost = [nameof(PortalPages.Offences), nameof(PortalPages.ModerationRules), nameof(PortalPages.Players)];

		// null means the endpoint asks for no permission of its own
		private static HashSet<string>? HostPermissions(string verb, string template)
		{
			(Type Type, MethodInfo Method)[] found = typeof(ApiPermissionAttribute).Assembly.GetTypes()
				.Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
				.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(m => (Type: t, Method: m)))
				.Where(p => p.Method.GetCustomAttributes<HttpMethodAttribute>().Any(a => a.Template == template && a.HttpMethods.Contains(verb)))
				.ToArray();
			Assert.Single(found);
			RequirePermissionAttribute[] attributes = found[0].Method.GetCustomAttributes<RequirePermissionAttribute>()
				.Concat(found[0].Type.GetCustomAttributes<RequirePermissionAttribute>(true)).ToArray();
			// every attribute must pass, so the callers are the permissions all of them list
			return attributes.Length == 0 ? null : attributes.Select(a => a.AnyOf.ToHashSet()).Aggregate((a, b) => { a.IntersectWith(b); return a; });
		}

		[Fact]
		public void EveryPageAsksForWhatTheHostAsksForItsMainData()
		{
			Assert.Equal(PortalPages.All.Select(p => p.Name).Order(), s_mainData.Keys.Order());
			foreach (PortalPage page in PortalPages.All)
			{
				HashSet<string> client = PermissionGroups.Expand([page.Permission]).Where(p => p.Length > 0).ToHashSet();
				HashSet<string>? host = s_mainData[page.Name].Select(e => HostPermissions(e.Verb, e.Template)).Aggregate((HashSet<string>?)new HashSet<string>(), (all, one) => all == null || one == null ? null : all.Union(one).ToHashSet());
				if (host == null)
				{
					Assert.True(client.Count == 0 || s_stricterThanTheHost.Contains(page.Name), page.Name);
				}
				else if (s_stricterThanTheHost.Contains(page.Name))
				{
					Assert.True(client.IsSubsetOf(host), page.Name);
				}
				else
				{
					Assert.True(client.SetEquals(host), $"{page.Name}: page {string.Join(",", client.Order())} host {string.Join(",", host.Order())}");
				}
			}
		}

		[Fact]
		public void TheSidebarKeepsNoPermissionCheckOfItsOwn()
		{
			string[] own = ClientFile("Layout", "PortalLayout.razor").Split('\n').Where(l => l.Contains("staff.Can(")).ToArray();
			Assert.All(own, l => Assert.Contains("ModerationEscalations", l));
			Assert.DoesNotContain(ClientFile("Layout", "PortalLayout.razor").Split('\n'), l => (l.Contains(".Can(") || l.Contains("CanAny(")) && !l.Contains("ModerationEscalations"));
		}

		[Fact]
		public void EveryPageRouteIsAnAdminRoute()
		{
			Assert.All(PortalPages.All, p => Assert.StartsWith("/admin", p.Route));
			Assert.Equal(PortalPages.All.Count, PortalPages.All.Select(p => p.Route).Distinct().Count());
		}
	}
}
