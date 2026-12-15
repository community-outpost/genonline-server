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


using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using System.Globalization;
using System.Net;
using System.Text;

namespace GenOnlineService.Identity
{
	// A player linked to a partner runs its API tokens and sign-in apps here, under the rules of PartnerSelfService.
	// A partner the player is not linked to answers like one that does not exist. A secret is shown once, in the answer to the form.
	public sealed partial class AccountsController
	{
		public const string PartnersPath = "/profile/partners";
		private const string PartnerTokenField = "token_id";
		private const string PartnerTokenNameField = "token_name";
		private const string PartnerScopeField = "scope";
		private const string PartnerDaysField = "days";
		private const string PartnerAllowedIpsField = "allowed_ips";
		private const string PartnerClientField = "client_id";
		private const string PartnerAppNameField = "app_name";
		private const string PartnerAppTypeField = "app_type";
		private const string PartnerRedirectUrisField = "redirect_uris";
		private const string PartnerEnabledField = "enabled";
		private const int PartnerDefaultTokenDays = 90;
		// long enough to put the new secret in place, short enough that a leaked one does not linger
		private const int PartnerRotateOverlapMinutes = 60;
		private const int PartnerChangesPerWindow = 30;

		private static readonly HashSet<string> s_partnerAnswers = new(StringComparer.Ordinal) { "revoked", "app_added", "app_saved", "app_off", "app_on" };

		private static string PartnerPath(long id) => PartnersPath + "/" + id.ToString(CultureInfo.InvariantCulture);

		private ApiTokenSettings PartnerTokenSettings => ApiTokenSettings.Read(HttpContext.RequestServices.GetRequiredService<IConfiguration>());

		private ContentResult PartnerMissing() => DeadEnd(404, "Partners.Missing.Title", "Partners.Missing.Body", "circle-alert", PartnersPath, "Partners.Back");

		private static string Encode(string? text) => WebUtility.HtmlEncode(text ?? String.Empty);

		// a permission is written as the API takes it, so not in a badge, which shows capitals
		private static string PermissionChip(string permission) => $"<code dir=\"ltr\" class=\"gp-key\">{Encode(permission)}</code>";

		[HttpGet("~" + PartnersPath)]
		public async Task<IActionResult> PartnersPage()
		{
			(User? user, IActionResult? redirect) = await SocialUser(PartnersPath);
			if (user == null)
			{
				return redirect!;
			}

			List<ServiceAccount> partners;
			await using (AppDbContext db = await Db.CreateDbContextAsync())
			{
				partners = await PartnerMembers.PartnersOfAsync(db, user.ID);
			}

			var body = new StringBuilder();
			body.Append(PortalLook.Intro(T("Partners.Intro")));
			string content = partners.Count == 0
				? PortalLook.Empty("handshake", T("Partners.EmptyTitle"), T("Partners.EmptyBody"))
				: String.Concat(partners.Select(p => PortalLook.Row(p.Name,
					(p.DisabledAt != null ? PortalLook.Badge(T("Partners.Disabled"), muted: true) : String.Empty)
					+ PortalLook.LinkButton(PartnerPath(p.ID), T("Partners.Open"), narrow: true))));
			body.Append(PortalLook.Card(T("Partners.List.Title"), T("Partners.List.Description"), content));
			return await AccountDocument(200, user, T("Partners.Title"), PartnersPath, body.ToString());
		}

		[HttpGet("~" + PartnersPath + "/{id:long}")]
		public async Task<IActionResult> PartnerPage(long id, [FromQuery(Name = AnswerField)] string? answer)
		{
			(User? user, IActionResult? redirect) = await SocialUser(PartnerPath(id));
			return user == null ? redirect! : await PartnerView(200, user, id, answer, null);
		}

		private async Task<IActionResult> PartnerPost(long id, Func<User, AppDbContext, Task<IActionResult>> act)
		{
			if (!await ValidForm())
			{
				return Expired();
			}
			(User? user, IActionResult? redirect) = await SocialUser(PartnerPath(id));
			if (user == null)
			{
				return redirect!;
			}
			if (!m_socialLimiter.TryConsume(("partner:user:" + user.ID.ToString(CultureInfo.InvariantCulture), PartnerChangesPerWindow)))
			{
				return await PartnerView(429, user, id, null, T("Partners.Error.TooMany"));
			}

			await using AppDbContext db = await Db.CreateDbContextAsync();
			try
			{
				return await act(user, db);
			}
			catch (ApiTokenAdminException ex)
			{
				return ex.Failure.Code == ErrorCodes.NotFound ? PartnerMissing() : await PartnerView(400, user, id, null, PartnerError(ex.Failure));
			}
			catch (DbUpdateException)
			{
				// two forms at once, for example the same client id twice
				return await PartnerView(409, user, id, null, T("Partners.Error.Conflict"));
			}
		}

		private string PartnerError(Failure failure)
		{
			string? field = failure.Params.GetType().GetProperty("Field")?.GetValue(failure.Params) as string;
			ApiTokenSettings settings = PartnerTokenSettings;
			return failure.Code switch
			{
				RestCodes.TokenLimitReached => T("Partners.Error.TokenLimit", settings.MaxActivePerOwner),
				RestCodes.Conflict => T("Partners.Error.Conflict"),
				// a scope the partner does not hold, or one that stays with staff
				ErrorCodes.Forbidden => T("Partners.Error.Scopes"),
				ErrorCodes.InvalidArgument => field switch
				{
					"name" => T("Partners.Error.Name"),
					"scopes" => T("Partners.Error.Scopes"),
					"allowed_ips" => T("Partners.Error.AllowedIps"),
					"expires_at" => T("Partners.Error.Lifetime", settings.MaxLifetimeDays),
					"disabled" => T("Partners.Error.Disabled"),
					"apps" => T("Partners.Error.AppLimit", PartnerMembers.MaxMemberApps),
					"client_id" => T("Partners.Error.ClientId"),
					"redirect_uris" => T("Partners.Error.RedirectUris"),
					"first_party" => T("Partners.Error.StaffManaged"),
					"staff_permission" => T("Partners.Error.StaffPermission"),
					"banned" => T("Partners.Error.Banned"),
					"staff_off" => T("Partners.Error.StaffOff"),
					_ => T("Partners.Error.Refused")
				},
				_ => T("Partners.Error.Refused")
			};
		}

		private static bool TryID(string? text, out long id) => Int64.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

		// one redirect URI per line, as the form says: a comma or a space can belong to a URI, so only a line break separates them
		private static List<string> Lines(string? text) =>
			(text ?? String.Empty).Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToList();

		[HttpPost("~" + PartnersPath + "/{id:long}/tokens")]
		public Task<IActionResult> PartnerTokenCreate(long id, [FromForm(Name = PartnerTokenNameField)] string? name, [FromForm(Name = PartnerScopeField)] string[]? scopes,
			[FromForm(Name = PartnerDaysField)] string? days, [FromForm(Name = PartnerAllowedIpsField)] string? allowedIps) => PartnerPost(id, async (user, db) =>
		{
			ApiTokenSettings settings = PartnerTokenSettings;
			if (!Int32.TryParse(days, NumberStyles.None, CultureInfo.InvariantCulture, out int lifetime) || lifetime < 1 || lifetime > settings.MaxLifetimeDays)
			{
				throw new ApiTokenAdminException("days", Result.Invalid("expires_at"));
			}

			(_, string secret) = await PartnerSelfService.MintAsync(db, settings, id, user.ID, (name ?? String.Empty).Trim(), ApiTokenFormat.ParseScopes(String.Join(' ', scopes ?? [])),
				String.IsNullOrWhiteSpace(allowedIps) ? null : allowedIps.Trim(), DateTime.UtcNow.AddDays(lifetime));
			// other instances follow on the reconcile tick, as after a change on the staff pages
			await ApiTokenCache.Reload(db);
			return await PartnerSecret(user, id, T("Partners.Secret.Token.Title"), [(T("Partners.Secret.Token"), secret)]);
		});

		[HttpPost("~" + PartnersPath + "/{id:long}/tokens/rotate")]
		public Task<IActionResult> PartnerTokenRotate(long id, [FromForm(Name = PartnerTokenField)] string? token) => PartnerPost(id, async (user, db) =>
		{
			if (!TryID(token, out long tokenID))
			{
				return PartnerMissing();
			}
			(_, string secret) = await PartnerSelfService.RotateAsync(db, PartnerTokenSettings, id, user.ID, tokenID, PartnerRotateOverlapMinutes);
			await ApiTokenCache.Reload(db);
			return await PartnerSecret(user, id, T("Partners.Secret.Token.Title"), [(T("Partners.Secret.Token"), secret)], T("Partners.Secret.Rotated", PartnerRotateOverlapMinutes));
		});

		[HttpPost("~" + PartnersPath + "/{id:long}/tokens/revoke")]
		public Task<IActionResult> PartnerTokenRevoke(long id, [FromForm(Name = PartnerTokenField)] string? token) => PartnerPost(id, async (user, db) =>
		{
			if (!TryID(token, out long tokenID))
			{
				return PartnerMissing();
			}
			await PartnerSelfService.RevokeAsync(db, id, user.ID, tokenID);
			await ApiTokenCache.Reload(db);
			return LocalRedirect($"{PartnerPath(id)}?{AnswerField}=revoked");
		});

		[HttpPost("~" + PartnersPath + "/{id:long}/apps")]
		public Task<IActionResult> PartnerAppCreate(long id, [FromForm(Name = PartnerClientField)] string? clientID, [FromForm(Name = PartnerAppNameField)] string? name,
			[FromForm(Name = PartnerAppTypeField)] string? type, [FromForm(Name = PartnerRedirectUrisField)] string? redirectUris) => PartnerPost(id, async (user, db) =>
		{
			(PartnerClientInfo client, string? secret) = await PartnerSelfService.CreateAppAsync(HttpContext.RequestServices, db, id, user.ID, clientID?.Trim(), name?.Trim(),
				type == OpenIddictConstants.ClientTypes.Confidential, Lines(redirectUris));
			await ClientRegistry.Reload(db);
			return secret == null
				? LocalRedirect($"{PartnerPath(id)}?{AnswerField}=app_added")
				: await PartnerSecret(user, id, T("Partners.Secret.App.Title"), [(T("Partners.Secret.ClientId"), client.ClientId), (T("Partners.Secret.ClientSecret"), secret)]);
		});

		[HttpPost("~" + PartnersPath + "/{id:long}/apps/update")]
		public Task<IActionResult> PartnerAppUpdate(long id, [FromForm(Name = PartnerClientField)] string? clientID, [FromForm(Name = PartnerAppNameField)] string? name,
			[FromForm(Name = PartnerRedirectUrisField)] string? redirectUris) => PartnerPost(id, async (user, db) =>
		{
			await PartnerSelfService.UpdateAppAsync(HttpContext.RequestServices, db, id, user.ID, clientID ?? String.Empty, name: (name ?? String.Empty).Trim(), redirectUris: Lines(redirectUris));
			await ClientRegistry.Reload(db);
			return LocalRedirect($"{PartnerPath(id)}?{AnswerField}=app_saved");
		});

		[HttpPost("~" + PartnersPath + "/{id:long}/apps/state")]
		public Task<IActionResult> PartnerAppState(long id, [FromForm(Name = PartnerClientField)] string? clientID, [FromForm(Name = PartnerEnabledField)] string? enabled) => PartnerPost(id, async (user, db) =>
		{
			bool bEnabled = enabled == "1";
			await PartnerSelfService.UpdateAppAsync(HttpContext.RequestServices, db, id, user.ID, clientID ?? String.Empty, bEnabled: bEnabled);
			await ClientRegistry.Reload(db);
			return LocalRedirect($"{PartnerPath(id)}?{AnswerField}={(bEnabled ? "app_on" : "app_off")}");
		});

		[HttpPost("~" + PartnersPath + "/{id:long}/apps/secret")]
		public Task<IActionResult> PartnerAppSecret(long id, [FromForm(Name = PartnerClientField)] string? clientID) => PartnerPost(id, async (user, db) =>
		{
			(PartnerClientInfo client, string? secret) = await PartnerSelfService.UpdateAppAsync(HttpContext.RequestServices, db, id, user.ID, clientID ?? String.Empty, bRotateSecret: true);
			await ClientRegistry.Reload(db);
			return await PartnerSecret(user, id, T("Partners.Secret.App.Title"), [(T("Partners.Secret.ClientId"), client.ClientId), (T("Partners.Secret.ClientSecret"), secret ?? String.Empty)]);
		});

		// The only page that carries a secret: never cached, and a reload asks before sending the form again
		private async Task<IActionResult> PartnerSecret(User user, long id, string title, IReadOnlyList<(string Label, string Value)> values, string? note = null)
		{
			var body = new StringBuilder();
			body.Append(PortalLook.Alert(T("Partners.Secret.Body"), success: true));
			string rows = String.Concat(values.Select(v => PortalLook.Row(v.Label, $"<code dir=\"ltr\" class=\"gp-key gp-break\">{Encode(v.Value)}</code>")));
			if (note != null)
			{
				rows += $"<p class=\"gp-hint gp-note\">{Encode(note)}</p>";
			}
			body.Append(PortalLook.Card(title, T("Partners.Secret.Description"), rows, PortalLook.LinkButton(PartnerPath(id), T("Partners.Secret.Done"), outline: false, narrow: true)));
			ContentResult page = await AccountDocument(200, user, title, PartnersPath, body.ToString());
			Response.Headers.CacheControl = "no-store";
			return page;
		}

		private string PartnerRowForm(long id, string action, string field, string value, string button, string? extra = null)
			=> $"{PostForm(PartnerPath(id) + action, "gp-inline")}{Hidden(field, value)}{extra}{button}</form>";

		private async Task<IActionResult> PartnerView(int status, User user, long id, string? code, string? error)
		{
			ServiceAccount? partner;
			List<string> permissions;
			List<ApiToken> tokens;
			DateTime now = DateTime.UtcNow;
			await using (AppDbContext db = await Db.CreateDbContextAsync())
			{
				partner = await PartnerSelfService.FindAsync(db, id, user.ID);
				if (partner == null)
				{
					return PartnerMissing();
				}
				permissions = await db.ServiceAccountPermissions.AsNoTracking().Where(p => p.ServiceAccountID == id).Select(p => p.Permission).OrderBy(p => p).ToListAsync();
				tokens = await db.ApiTokens.AsNoTracking().Where(t => t.OwnerServiceID == id && t.ExpiresAt > now && (t.RevokedAt == null || t.RevokedAt > now)).OrderByDescending(t => t.ID).ToListAsync();
			}
			List<PartnerClientInfo> apps = await PartnerAdmin.ListClients(HttpContext.RequestServices, id);
			ApiTokenSettings settings = PartnerTokenSettings;
			bool writable = partner.DisabledAt == null;
			List<string> mintable = permissions.Where(PartnerSelfService.IsMintable).ToList();
			HashSet<string> offByStaff;
			await using (AppDbContext db = await Db.CreateDbContextAsync())
			{
				offByStaff = await PartnerSelfService.TurnedOffByStaffAsync(db, id, apps.Select(a => a.ClientId).ToList());
			}

			var body = new StringBuilder();
			body.Append(PortalLook.WayOn(PartnersPath, T("Partners.Back")));
			if (error != null)
			{
				body.Append(PortalLook.Alert(error));
			}
			else if (code != null && s_partnerAnswers.Contains(code))
			{
				body.Append(PortalLook.Alert(T("Partners.Done." + code), success: true));
			}
			if (!writable)
			{
				body.Append(PortalLook.Alert(T("Partners.Disabled.Note")));
			}

			var about = new StringBuilder();
			about.Append(PortalLook.Row(T("Partners.About.Name"), $"<bdi>{Encode(partner.Name)}</bdi>"));
			if (partner.Description.Length > 0)
			{
				about.Append(PortalLook.Row(T("Partners.About.DescriptionLabel"), $"<bdi>{Encode(partner.Description)}</bdi>"));
			}
			about.Append(PortalLook.Row(T("Partners.About.Permissions"), permissions.Count == 0
				? PortalLook.Badge(T("Partners.About.NoPermissions"), muted: true)
				: $"<span class=\"gp-badges\">{String.Concat(permissions.Select(p => PartnerSelfService.IsMintable(p) ? PermissionChip(p) : PortalLook.Badge(T("Partners.About.StaffOnly", p), muted: true)))}</span>"));
			body.Append(PortalLook.Card(T("Partners.About.Title"), T("Partners.About.Description"), about.ToString()));

			var tokenRows = new StringBuilder();
			foreach (ApiToken token in tokens)
			{
				List<string> scopes = ApiTokenFormat.ParseScopes(token.Scopes);
				string tokenID = token.ID.ToString(CultureInfo.InvariantCulture);
				// a rotated token is on its way out: its row shows when it stops and can only be revoked sooner
				bool rotated = token.RevokedAt != null;
				string meta = T(rotated ? "Partners.Tokens.MetaStops" : "Partners.Tokens.Meta", token.TokenLast4, Day(token.RevokedAt ?? token.ExpiresAt))
					+ " · " + (token.LastUsedAt is DateTime used ? T("Partners.Tokens.LastUsed", Day(used)) : T("Partners.Tokens.NeverUsed"));
				string actions = scopes.Any(Permissions.IsPrivileged)
					? PortalLook.Badge(T("Partners.StaffManaged"), muted: true)
					: (writable && !rotated && scopes.All(PartnerSelfService.IsMintable) ? PartnerRowForm(id, "/tokens/rotate", PartnerTokenField, tokenID, PortalLook.ActionButton(T("Partners.Tokens.Rotate"), "outline")) : String.Empty)
						+ PartnerRowForm(id, "/tokens/revoke", PartnerTokenField, tokenID, PortalLook.ActionButton(T("Partners.Tokens.Revoke"), "ghost"));
				tokenRows.Append(PortalLook.Row(token.Name,
					$"<span class=\"gp-badges\">{String.Concat(scopes.Select(PermissionChip))}</span><span class=\"gp-hint\"><bdi>{Encode(meta)}</bdi></span><span class=\"gp-row-actions\">{actions}</span>"));
			}
			string tokenContent = tokens.Count == 0 ? PortalLook.Empty("key-round", T("Partners.Tokens.EmptyTitle"), T("Partners.Tokens.EmptyBody"), small: true) : tokenRows.ToString();
			body.Append(PortalLook.Card(T("Partners.Tokens.Title"), T("Partners.Tokens.Description", tokens.Count, settings.MaxActivePerOwner, PartnerRotateOverlapMinutes), tokenContent));

			if (writable)
			{
				if (mintable.Count == 0)
				{
					body.Append(PortalLook.Card(T("Partners.Tokens.New.Title"), T("Partners.Tokens.New.NoPermissions"), String.Empty));
				}
				else
				{
					var form = new StringBuilder();
					form.Append(PortalLook.Field("partner-token-name", T("Partners.Tokens.New.Name"), $"type=\"text\" name=\"{PartnerTokenNameField}\" maxlength=\"{ApiToken.NameMaxLength}\" autocomplete=\"off\" required",
						hint: Encode(T("Partners.Tokens.New.NameHint"))));
					form.Append(CultureInfo.InvariantCulture, $"<fieldset class=\"gp-checks\"><legend class=\"gp-label\">{Encode(T("Partners.Tokens.New.Permissions"))}</legend>");
					foreach (string permission in mintable)
					{
						form.Append(CultureInfo.InvariantCulture, $"<label class=\"gp-check\"><input type=\"checkbox\" name=\"{PartnerScopeField}\" value=\"{Encode(permission)}\"{(mintable.Count == 1 ? " checked" : String.Empty)}><span class=\"gp-check-text\"><strong dir=\"ltr\">{Encode(permission)}</strong></span></label>");
					}
					form.Append("</fieldset>");
					string maxDays = settings.MaxLifetimeDays.ToString(CultureInfo.InvariantCulture);
					form.Append(PortalLook.Field("partner-token-days", T("Partners.Tokens.New.Days"), $"type=\"number\" name=\"{PartnerDaysField}\" min=\"1\" max=\"{maxDays}\" inputmode=\"numeric\" required",
						Math.Min(PartnerDefaultTokenDays, settings.MaxLifetimeDays).ToString(CultureInfo.InvariantCulture), hint: Encode(T("Partners.Tokens.New.DaysHint", settings.MaxLifetimeDays))));
					form.Append(PortalLook.Field("partner-token-ips", T("Partners.Tokens.New.AllowedIps"), $"type=\"text\" name=\"{PartnerAllowedIpsField}\" maxlength=\"512\" autocomplete=\"off\" spellcheck=\"false\" dir=\"ltr\"",
						hint: Encode(T("Partners.Tokens.New.AllowedIpsHint"))));
					body.Append(PostForm(PartnerPath(id) + "/tokens", "gp-form"));
					body.Append(PortalLook.Card(T("Partners.Tokens.New.Title"), T("Partners.Tokens.New.Description"), form.ToString(), PortalLook.Submit(T("Partners.Tokens.New.Submit"), narrow: true, icon: "key-round")));
					body.Append("</form>");
				}
			}

			var appRows = new StringBuilder();
			foreach (PartnerClientInfo app in apps)
			{
				bool bConfidential = app.Type == OpenIddictConstants.ClientTypes.Confidential;
				string badges = PortalLook.Badge(T(bConfidential ? "Partners.Apps.Type.Confidential" : "Partners.Apps.Type.Public"), muted: true)
					+ (app.Enabled ? String.Empty : PortalLook.Badge(T(offByStaff.Contains(app.ClientId) ? "Partners.Apps.OffByStaff" : "Partners.Apps.Off"), muted: true));
				string actions = String.Empty;
				string edit = String.Empty;
				if (app.FirstParty || offByStaff.Contains(app.ClientId))
				{
					actions = PortalLook.Badge(T("Partners.StaffManaged"), muted: true);
				}
				else if (writable)
				{
					actions = PartnerRowForm(id, "/apps/state", PartnerClientField, app.ClientId, PortalLook.ActionButton(T(app.Enabled ? "Partners.Apps.Disable" : "Partners.Apps.Enable"), "outline"), Hidden(PartnerEnabledField, app.Enabled ? "0" : "1"))
						+ (bConfidential ? PartnerRowForm(id, "/apps/secret", PartnerClientField, app.ClientId, PortalLook.ActionButton(T("Partners.Apps.NewSecret"), "ghost")) : String.Empty);
					edit = $"<details class=\"gp-edit\"><summary>{Encode(T("Partners.Apps.Edit"))}</summary>{PostForm(PartnerPath(id) + "/apps/update", "gp-form")}{Hidden(PartnerClientField, app.ClientId)}"
						+ PortalLook.Field("partner-app-name-" + app.ClientId, T("Partners.Apps.New.Name"), $"type=\"text\" name=\"{PartnerAppNameField}\" maxlength=\"100\" autocomplete=\"off\" required", app.Name)
						+ RedirectUrisField("partner-app-uris-" + app.ClientId, String.Join('\n', app.RedirectUris))
						+ PortalLook.Submit(T("Partners.Apps.Save"), narrow: true) + "</form></details>";
				}
				appRows.Append(PortalLook.Row(app.Name,
					$"<code dir=\"ltr\" class=\"gp-key\">{Encode(app.ClientId)}</code>{badges}<span class=\"gp-hint gp-break\" dir=\"ltr\">{Encode(String.Join("  ", app.RedirectUris))}</span><span class=\"gp-row-actions\">{actions}</span>"));
				appRows.Append(edit);
			}
			string appContent = apps.Count == 0 ? PortalLook.Empty("app-window", T("Partners.Apps.EmptyTitle"), T("Partners.Apps.EmptyBody"), small: true) : appRows.ToString();
			body.Append(PortalLook.Card(T("Partners.Apps.Title"), T("Partners.Apps.Description", apps.Count, PartnerMembers.MaxMemberApps), appContent));

			if (writable && apps.Count < PartnerMembers.MaxMemberApps)
			{
				var form = new StringBuilder();
				form.Append(PortalLook.Field("partner-app-id", T("Partners.Apps.New.ClientId"),
					$"type=\"text\" name=\"{PartnerClientField}\" minlength=\"3\" maxlength=\"32\" pattern=\"[a-z0-9_]+\" autocomplete=\"off\" autocapitalize=\"off\" spellcheck=\"false\" dir=\"ltr\" required",
					hint: Encode(T("Partners.Apps.New.ClientIdHint"))));
				form.Append(PortalLook.Field("partner-app-name", T("Partners.Apps.New.Name"), $"type=\"text\" name=\"{PartnerAppNameField}\" maxlength=\"100\" autocomplete=\"off\" required", hint: Encode(T("Partners.Apps.New.NameHint"))));
				form.Append(CultureInfo.InvariantCulture, $"<div class=\"gp-field\"><label for=\"partner-app-type\" class=\"gp-label\">{Encode(T("Partners.Apps.New.Type"))}</label>");
				form.Append(CultureInfo.InvariantCulture, $"<select id=\"partner-app-type\" class=\"gp-input\" name=\"{PartnerAppTypeField}\" aria-describedby=\"partner-app-type-hint\">");
				form.Append(CultureInfo.InvariantCulture, $"<option value=\"{OpenIddictConstants.ClientTypes.Confidential}\">{Encode(T("Partners.Apps.Type.Confidential"))}</option>");
				form.Append(CultureInfo.InvariantCulture, $"<option value=\"{OpenIddictConstants.ClientTypes.Public}\">{Encode(T("Partners.Apps.Type.Public"))}</option></select>");
				form.Append(CultureInfo.InvariantCulture, $"<p id=\"partner-app-type-hint\" class=\"gp-hint\">{Encode(T("Partners.Apps.New.TypeHint"))}</p></div>");
				form.Append(RedirectUrisField("partner-app-uris", null));
				body.Append(PostForm(PartnerPath(id) + "/apps", "gp-form"));
				body.Append(PortalLook.Card(T("Partners.Apps.New.Title"), T("Partners.Apps.New.Description"), form.ToString(), PortalLook.Submit(T("Partners.Apps.New.Submit"), narrow: true, icon: "plus")));
				body.Append("</form>");
			}

			return await AccountDocument(status, user, partner.Name, PartnersPath, body.ToString());
		}

		private string RedirectUrisField(string id, string? value)
			=> $"<div class=\"gp-field\"><label for=\"{Encode(id)}\" class=\"gp-label\">{Encode(T("Partners.Apps.RedirectUris"))}</label>"
				+ $"<textarea id=\"{Encode(id)}\" class=\"gp-input gp-textarea\" name=\"{PartnerRedirectUrisField}\" rows=\"3\" maxlength=\"2000\" autocomplete=\"off\" spellcheck=\"false\" dir=\"ltr\" aria-describedby=\"{Encode(id)}-hint\" required>{Encode(value)}</textarea>"
				+ $"<p id=\"{Encode(id)}-hint\" class=\"gp-hint\">{Encode(T("Partners.Apps.New.RedirectUrisHint"))}</p></div>";
	}
}
