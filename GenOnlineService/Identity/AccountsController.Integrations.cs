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
	// A player linked to an integration runs its API tokens and sign-in apps here, under the rules of IntegrationSelfService.
	// An integration the player is not linked to answers like one that does not exist. A secret is shown once, in the answer to the form.
	public sealed partial class AccountsController
	{
		public const string IntegrationsPath = "/profile/integrations";
		public const string OldIntegrationsPath = "/profile/partners";
		private const string IntegrationTokenField = "token_id";
		private const string IntegrationTokenNameField = "token_name";
		private const string IntegrationScopeField = "scope";
		private const string IntegrationDaysField = "days";
		private const string IntegrationAllowedIpsField = "allowed_ips";
		private const string IntegrationClientField = "client_id";
		private const string IntegrationAppNameField = "app_name";
		private const string IntegrationAppTypeField = "app_type";
		private const string IntegrationRedirectUrisField = "redirect_uris";
		private const string IntegrationEnabledField = "enabled";
		private const int IntegrationDefaultTokenDays = 90;
		// long enough to put the new secret in place, short enough that a leaked one does not linger
		private const int IntegrationRotateOverlapMinutes = 60;
		private const int IntegrationChangesPerWindow = 30;

		private static readonly HashSet<string> s_integrationAnswers = new(StringComparer.Ordinal) { "revoked", "app_added", "app_saved", "app_off", "app_on" };

		private static string IntegrationPath(long id) => IntegrationsPath + "/" + id.ToString(CultureInfo.InvariantCulture);

		private ApiTokenSettings IntegrationTokenSettings => ApiTokenSettings.Read(HttpContext.RequestServices.GetRequiredService<IConfiguration>());

		private ContentResult IntegrationMissing() => DeadEnd(404, "Integrations.Missing.Title", "Integrations.Missing.Body", "circle-alert", IntegrationsPath, "Integrations.Back");

		private static string Encode(string? text) => WebUtility.HtmlEncode(text ?? String.Empty);

		// a permission is written as the API takes it, so not in a badge, which shows capitals
		private static string PermissionChip(string permission) => $"<code dir=\"ltr\" class=\"gp-key\">{Encode(permission)}</code>";

		[HttpGet("~" + IntegrationsPath)]
		public async Task<IActionResult> IntegrationsPage()
		{
			(User? user, IActionResult? redirect) = await SocialUser(IntegrationsPath);
			if (user == null)
			{
				return redirect!;
			}

			List<ServiceAccount> integrations;
			await using (AppDbContext db = await Db.CreateDbContextAsync())
			{
				integrations = await IntegrationMembers.IntegrationsOfAsync(db, user.ID);
			}

			var body = new StringBuilder();
			body.Append(PortalLook.Intro(T("Integrations.Intro")));
			string content = integrations.Count == 0
				? PortalLook.Empty("handshake", T("Integrations.EmptyTitle"), T("Integrations.EmptyBody"))
				: String.Concat(integrations.Select(p => PortalLook.Row(p.Name,
					(p.DisabledAt != null ? PortalLook.Badge(T("Integrations.Disabled"), muted: true) : String.Empty)
					+ PortalLook.LinkButton(IntegrationPath(p.ID), T("Integrations.Open"), narrow: true))));
			body.Append(PortalLook.Card(T("Integrations.List.Title"), T("Integrations.List.Description"), content));
			return await AccountDocument(200, user, T("Integrations.Title"), IntegrationsPath, body.ToString());
		}

		[HttpGet("~" + IntegrationsPath + "/{id:long}")]
		public async Task<IActionResult> IntegrationPage(long id, [FromQuery(Name = AnswerField)] string? answer)
		{
			(User? user, IActionResult? redirect) = await SocialUser(IntegrationPath(id));
			return user == null ? redirect! : await IntegrationView(200, user, id, answer, null);
		}

		// The pages were called partners before: a bookmark or an old link lands on the same page under the new name.
		// Only GET, as the forms post to the new paths.
		[HttpGet("~" + OldIntegrationsPath + "/{**rest}")]
		public IActionResult OldIntegrationsPage(string? rest)
			=> LocalRedirectPermanent(IntegrationsPath + (String.IsNullOrEmpty(rest) ? String.Empty : "/" + rest) + Request.QueryString);

		private async Task<IActionResult> IntegrationPost(long id, Func<User, AppDbContext, Task<IActionResult>> act)
		{
			if (!await ValidForm())
			{
				return Expired();
			}
			(User? user, IActionResult? redirect) = await SocialUser(IntegrationPath(id));
			if (user == null)
			{
				return redirect!;
			}
			if (!m_socialLimiter.TryConsume(("integration:user:" + user.ID.ToString(CultureInfo.InvariantCulture), IntegrationChangesPerWindow)))
			{
				return await IntegrationView(429, user, id, null, T("Integrations.Error.TooMany"));
			}

			await using AppDbContext db = await Db.CreateDbContextAsync();
			try
			{
				return await act(user, db);
			}
			catch (ApiTokenAdminException ex)
			{
				return ex.Failure.Code == ErrorCodes.NotFound ? IntegrationMissing() : await IntegrationView(400, user, id, null, IntegrationError(ex.Failure));
			}
			catch (DbUpdateException)
			{
				// two forms at once, for example the same client id twice
				return await IntegrationView(409, user, id, null, T("Integrations.Error.Conflict"));
			}
		}

		private string IntegrationError(Failure failure)
		{
			string? field = failure.Params.GetType().GetProperty("Field")?.GetValue(failure.Params) as string;
			ApiTokenSettings settings = IntegrationTokenSettings;
			return failure.Code switch
			{
				RestCodes.TokenLimitReached => T("Integrations.Error.TokenLimit", settings.MaxActivePerOwner),
				RestCodes.Conflict => T("Integrations.Error.Conflict"),
				// a scope the integration does not hold, or one that stays with staff
				ErrorCodes.Forbidden => T("Integrations.Error.Scopes"),
				ErrorCodes.InvalidArgument => field switch
				{
					"name" => T("Integrations.Error.Name"),
					"scopes" => T("Integrations.Error.Scopes"),
					"allowed_ips" => T("Integrations.Error.AllowedIps"),
					"expires_at" => T("Integrations.Error.Lifetime", settings.MaxLifetimeDays),
					"disabled" => T("Integrations.Error.Disabled"),
					"apps" => T("Integrations.Error.AppLimit", IntegrationMembers.MaxMemberApps),
					"client_id" => T("Integrations.Error.ClientId"),
					"redirect_uris" => T("Integrations.Error.RedirectUris"),
					"first_party" => T("Integrations.Error.StaffManaged"),
					"staff_permission" => T("Integrations.Error.StaffPermission"),
					"banned" => T("Integrations.Error.Banned"),
					"staff_off" => T("Integrations.Error.StaffOff"),
					_ => T("Integrations.Error.Refused")
				},
				_ => T("Integrations.Error.Refused")
			};
		}

		private static bool TryID(string? text, out long id) => Int64.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

		// one redirect URI per line, as the form says: a comma or a space can belong to a URI, so only a line break separates them
		private static List<string> Lines(string? text) =>
			(text ?? String.Empty).Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToList();

		[HttpPost("~" + IntegrationsPath + "/{id:long}/tokens")]
		public Task<IActionResult> IntegrationTokenCreate(long id, [FromForm(Name = IntegrationTokenNameField)] string? name, [FromForm(Name = IntegrationScopeField)] string[]? scopes,
			[FromForm(Name = IntegrationDaysField)] string? days, [FromForm(Name = IntegrationAllowedIpsField)] string? allowedIps) => IntegrationPost(id, async (user, db) =>
		{
			ApiTokenSettings settings = IntegrationTokenSettings;
			if (!Int32.TryParse(days, NumberStyles.None, CultureInfo.InvariantCulture, out int lifetime) || lifetime < 1 || lifetime > settings.MaxLifetimeDays)
			{
				throw new ApiTokenAdminException("days", Result.Invalid("expires_at"));
			}

			(_, string secret) = await IntegrationSelfService.MintAsync(db, settings, id, user.ID, (name ?? String.Empty).Trim(), ApiTokenFormat.ParseScopes(String.Join(' ', scopes ?? [])),
				String.IsNullOrWhiteSpace(allowedIps) ? null : allowedIps.Trim(), DateTime.UtcNow.AddDays(lifetime));
			// other instances follow on the reconcile tick, as after a change on the staff pages
			await ApiTokenCache.Reload(db);
			return await IntegrationSecret(user, id, T("Integrations.Secret.Token.Title"), [(T("Integrations.Secret.Token"), secret)]);
		});

		[HttpPost("~" + IntegrationsPath + "/{id:long}/tokens/rotate")]
		public Task<IActionResult> IntegrationTokenRotate(long id, [FromForm(Name = IntegrationTokenField)] string? token) => IntegrationPost(id, async (user, db) =>
		{
			if (!TryID(token, out long tokenID))
			{
				return IntegrationMissing();
			}
			(_, string secret) = await IntegrationSelfService.RotateAsync(db, IntegrationTokenSettings, id, user.ID, tokenID, IntegrationRotateOverlapMinutes);
			await ApiTokenCache.Reload(db);
			return await IntegrationSecret(user, id, T("Integrations.Secret.Token.Title"), [(T("Integrations.Secret.Token"), secret)], T("Integrations.Secret.Rotated", IntegrationRotateOverlapMinutes));
		});

		[HttpPost("~" + IntegrationsPath + "/{id:long}/tokens/revoke")]
		public Task<IActionResult> IntegrationTokenRevoke(long id, [FromForm(Name = IntegrationTokenField)] string? token) => IntegrationPost(id, async (user, db) =>
		{
			if (!TryID(token, out long tokenID))
			{
				return IntegrationMissing();
			}
			await IntegrationSelfService.RevokeAsync(db, id, user.ID, tokenID);
			await ApiTokenCache.Reload(db);
			return LocalRedirect($"{IntegrationPath(id)}?{AnswerField}=revoked");
		});

		[HttpPost("~" + IntegrationsPath + "/{id:long}/apps")]
		public Task<IActionResult> IntegrationAppCreate(long id, [FromForm(Name = IntegrationClientField)] string? clientID, [FromForm(Name = IntegrationAppNameField)] string? name,
			[FromForm(Name = IntegrationAppTypeField)] string? type, [FromForm(Name = IntegrationRedirectUrisField)] string? redirectUris) => IntegrationPost(id, async (user, db) =>
		{
			(IntegrationClientInfo client, string? secret) = await IntegrationSelfService.CreateAppAsync(HttpContext.RequestServices, db, id, user.ID, clientID?.Trim(), name?.Trim(),
				type == OpenIddictConstants.ClientTypes.Confidential, Lines(redirectUris));
			await ClientRegistry.Reload(db);
			return secret == null
				? LocalRedirect($"{IntegrationPath(id)}?{AnswerField}=app_added")
				: await IntegrationSecret(user, id, T("Integrations.Secret.App.Title"), [(T("Integrations.Secret.ClientId"), client.ClientId), (T("Integrations.Secret.ClientSecret"), secret)]);
		});

		[HttpPost("~" + IntegrationsPath + "/{id:long}/apps/update")]
		public Task<IActionResult> IntegrationAppUpdate(long id, [FromForm(Name = IntegrationClientField)] string? clientID, [FromForm(Name = IntegrationAppNameField)] string? name,
			[FromForm(Name = IntegrationRedirectUrisField)] string? redirectUris) => IntegrationPost(id, async (user, db) =>
		{
			await IntegrationSelfService.UpdateAppAsync(HttpContext.RequestServices, db, id, user.ID, clientID ?? String.Empty, name: (name ?? String.Empty).Trim(), redirectUris: Lines(redirectUris));
			await ClientRegistry.Reload(db);
			return LocalRedirect($"{IntegrationPath(id)}?{AnswerField}=app_saved");
		});

		[HttpPost("~" + IntegrationsPath + "/{id:long}/apps/state")]
		public Task<IActionResult> IntegrationAppState(long id, [FromForm(Name = IntegrationClientField)] string? clientID, [FromForm(Name = IntegrationEnabledField)] string? enabled) => IntegrationPost(id, async (user, db) =>
		{
			bool bEnabled = enabled == "1";
			await IntegrationSelfService.UpdateAppAsync(HttpContext.RequestServices, db, id, user.ID, clientID ?? String.Empty, bEnabled: bEnabled);
			await ClientRegistry.Reload(db);
			return LocalRedirect($"{IntegrationPath(id)}?{AnswerField}={(bEnabled ? "app_on" : "app_off")}");
		});

		[HttpPost("~" + IntegrationsPath + "/{id:long}/apps/secret")]
		public Task<IActionResult> IntegrationAppSecret(long id, [FromForm(Name = IntegrationClientField)] string? clientID) => IntegrationPost(id, async (user, db) =>
		{
			(IntegrationClientInfo client, string? secret) = await IntegrationSelfService.UpdateAppAsync(HttpContext.RequestServices, db, id, user.ID, clientID ?? String.Empty, bRotateSecret: true);
			await ClientRegistry.Reload(db);
			return await IntegrationSecret(user, id, T("Integrations.Secret.App.Title"), [(T("Integrations.Secret.ClientId"), client.ClientId), (T("Integrations.Secret.ClientSecret"), secret ?? String.Empty)]);
		});

		// The only page that carries a secret: never cached, and a reload asks before sending the form again
		private async Task<IActionResult> IntegrationSecret(User user, long id, string title, IReadOnlyList<(string Label, string Value)> values, string? note = null)
		{
			var body = new StringBuilder();
			body.Append(PortalLook.Alert(T("Integrations.Secret.Body"), success: true));
			string rows = String.Concat(values.Select(v => PortalLook.Row(v.Label, $"<code dir=\"ltr\" class=\"gp-key gp-break\">{Encode(v.Value)}</code>")));
			if (note != null)
			{
				rows += $"<p class=\"gp-hint gp-note\">{Encode(note)}</p>";
			}
			body.Append(PortalLook.Card(title, T("Integrations.Secret.Description"), rows, PortalLook.LinkButton(IntegrationPath(id), T("Integrations.Secret.Done"), outline: false, narrow: true)));
			ContentResult page = await AccountDocument(200, user, title, IntegrationsPath, body.ToString());
			Response.Headers.CacheControl = "no-store";
			return page;
		}

		private string IntegrationRowForm(long id, string action, string field, string value, string button, string? extra = null)
			=> $"{PostForm(IntegrationPath(id) + action, "gp-inline")}{Hidden(field, value)}{extra}{button}</form>";

		private async Task<IActionResult> IntegrationView(int status, User user, long id, string? code, string? error)
		{
			ServiceAccount? integration;
			List<string> permissions;
			List<ApiToken> tokens;
			DateTime now = DateTime.UtcNow;
			await using (AppDbContext db = await Db.CreateDbContextAsync())
			{
				integration = await IntegrationSelfService.FindAsync(db, id, user.ID);
				if (integration == null)
				{
					return IntegrationMissing();
				}
				permissions = await db.ServiceAccountPermissions.AsNoTracking().Where(p => p.ServiceAccountID == id).Select(p => p.Permission).OrderBy(p => p).ToListAsync();
				tokens = await db.ApiTokens.AsNoTracking().Where(t => t.OwnerServiceID == id && t.ExpiresAt > now && (t.RevokedAt == null || t.RevokedAt > now)).OrderByDescending(t => t.ID).ToListAsync();
			}
			List<IntegrationClientInfo> apps = await IntegrationAdmin.ListClients(HttpContext.RequestServices, id);
			ApiTokenSettings settings = IntegrationTokenSettings;
			bool writable = integration.DisabledAt == null;
			List<string> mintable = permissions.Where(IntegrationSelfService.IsMintable).ToList();
			HashSet<string> offByStaff;
			await using (AppDbContext db = await Db.CreateDbContextAsync())
			{
				offByStaff = await IntegrationSelfService.TurnedOffByStaffAsync(db, id, apps.Select(a => a.ClientId).ToList());
			}

			var body = new StringBuilder();
			body.Append(PortalLook.WayOn(IntegrationsPath, T("Integrations.Back")));
			if (error != null)
			{
				body.Append(PortalLook.Alert(error));
			}
			else if (code != null && s_integrationAnswers.Contains(code))
			{
				body.Append(PortalLook.Alert(T("Integrations.Done." + code), success: true));
			}
			if (!writable)
			{
				body.Append(PortalLook.Alert(T("Integrations.Disabled.Note")));
			}

			var about = new StringBuilder();
			about.Append(PortalLook.Row(T("Integrations.About.Name"), $"<bdi>{Encode(integration.Name)}</bdi>"));
			if (integration.Description.Length > 0)
			{
				about.Append(PortalLook.Row(T("Integrations.About.DescriptionLabel"), $"<bdi>{Encode(integration.Description)}</bdi>"));
			}
			about.Append(PortalLook.Row(T("Integrations.About.Permissions"), permissions.Count == 0
				? PortalLook.Badge(T("Integrations.About.NoPermissions"), muted: true)
				: $"<span class=\"gp-badges\">{String.Concat(permissions.Select(p => IntegrationSelfService.IsMintable(p) ? PermissionChip(p) : PortalLook.Badge(T("Integrations.About.StaffOnly", p), muted: true)))}</span>"));
			body.Append(PortalLook.Card(T("Integrations.About.Title"), T("Integrations.About.Description"), about.ToString()));

			var tokenRows = new StringBuilder();
			foreach (ApiToken token in tokens)
			{
				List<string> scopes = ApiTokenFormat.ParseScopes(token.Scopes);
				string tokenID = token.ID.ToString(CultureInfo.InvariantCulture);
				// a rotated token is on its way out: its row shows when it stops and can only be revoked sooner
				bool rotated = token.RevokedAt != null;
				string meta = T(rotated ? "Integrations.Tokens.MetaStops" : "Integrations.Tokens.Meta", token.TokenLast4, Day(token.RevokedAt ?? token.ExpiresAt))
					+ " · " + (token.LastUsedAt is DateTime used ? T("Integrations.Tokens.LastUsed", Day(used)) : T("Integrations.Tokens.NeverUsed"));
				string actions = scopes.Any(Permissions.IsPrivileged)
					? PortalLook.Badge(T("Integrations.StaffManaged"), muted: true)
					: (writable && !rotated && scopes.All(IntegrationSelfService.IsMintable) ? IntegrationRowForm(id, "/tokens/rotate", IntegrationTokenField, tokenID, PortalLook.ActionButton(T("Integrations.Tokens.Rotate"), "outline")) : String.Empty)
						+ IntegrationRowForm(id, "/tokens/revoke", IntegrationTokenField, tokenID, PortalLook.ActionButton(T("Integrations.Tokens.Revoke"), "ghost"));
				tokenRows.Append(PortalLook.Row(token.Name,
					$"<span class=\"gp-badges\">{String.Concat(scopes.Select(PermissionChip))}</span><span class=\"gp-hint\"><bdi>{Encode(meta)}</bdi></span><span class=\"gp-row-actions\">{actions}</span>"));
			}
			string tokenContent = tokens.Count == 0 ? PortalLook.Empty("key-round", T("Integrations.Tokens.EmptyTitle"), T("Integrations.Tokens.EmptyBody"), small: true) : tokenRows.ToString();
			body.Append(PortalLook.Card(T("Integrations.Tokens.Title"), T("Integrations.Tokens.Description", tokens.Count, settings.MaxActivePerOwner, IntegrationRotateOverlapMinutes), tokenContent));

			if (writable)
			{
				if (mintable.Count == 0)
				{
					body.Append(PortalLook.Card(T("Integrations.Tokens.New.Title"), T("Integrations.Tokens.New.NoPermissions"), String.Empty));
				}
				else
				{
					var form = new StringBuilder();
					form.Append(PortalLook.Field("integration-token-name", T("Integrations.Tokens.New.Name"), $"type=\"text\" name=\"{IntegrationTokenNameField}\" maxlength=\"{ApiToken.NameMaxLength}\" autocomplete=\"off\" required",
						hint: Encode(T("Integrations.Tokens.New.NameHint"))));
					form.Append(CultureInfo.InvariantCulture, $"<fieldset class=\"gp-checks\"><legend class=\"gp-label\">{Encode(T("Integrations.Tokens.New.Permissions"))}</legend>");
					foreach (string permission in mintable)
					{
						form.Append(CultureInfo.InvariantCulture, $"<label class=\"gp-check\"><input type=\"checkbox\" name=\"{IntegrationScopeField}\" value=\"{Encode(permission)}\"{(mintable.Count == 1 ? " checked" : String.Empty)}><span class=\"gp-check-text\"><strong dir=\"ltr\">{Encode(permission)}</strong></span></label>");
					}
					form.Append("</fieldset>");
					string maxDays = settings.MaxLifetimeDays.ToString(CultureInfo.InvariantCulture);
					form.Append(PortalLook.Field("integration-token-days", T("Integrations.Tokens.New.Days"), $"type=\"number\" name=\"{IntegrationDaysField}\" min=\"1\" max=\"{maxDays}\" inputmode=\"numeric\" required",
						Math.Min(IntegrationDefaultTokenDays, settings.MaxLifetimeDays).ToString(CultureInfo.InvariantCulture), hint: Encode(T("Integrations.Tokens.New.DaysHint", settings.MaxLifetimeDays))));
					form.Append(PortalLook.Field("integration-token-ips", T("Integrations.Tokens.New.AllowedIps"), $"type=\"text\" name=\"{IntegrationAllowedIpsField}\" maxlength=\"512\" autocomplete=\"off\" spellcheck=\"false\" dir=\"ltr\"",
						hint: Encode(T("Integrations.Tokens.New.AllowedIpsHint"))));
					body.Append(PostForm(IntegrationPath(id) + "/tokens", "gp-form"));
					body.Append(PortalLook.Card(T("Integrations.Tokens.New.Title"), T("Integrations.Tokens.New.Description"), form.ToString(), PortalLook.Submit(T("Integrations.Tokens.New.Submit"), narrow: true, icon: "key-round")));
					body.Append("</form>");
				}
			}

			var appRows = new StringBuilder();
			foreach (IntegrationClientInfo app in apps)
			{
				bool bConfidential = app.Type == OpenIddictConstants.ClientTypes.Confidential;
				string badges = PortalLook.Badge(T(bConfidential ? "Integrations.Apps.Type.Confidential" : "Integrations.Apps.Type.Public"), muted: true)
					+ (app.Enabled ? String.Empty : PortalLook.Badge(T(offByStaff.Contains(app.ClientId) ? "Integrations.Apps.OffByStaff" : "Integrations.Apps.Off"), muted: true));
				string actions = String.Empty;
				string edit = String.Empty;
				if (app.FirstParty || offByStaff.Contains(app.ClientId))
				{
					actions = PortalLook.Badge(T("Integrations.StaffManaged"), muted: true);
				}
				else if (writable)
				{
					actions = IntegrationRowForm(id, "/apps/state", IntegrationClientField, app.ClientId, PortalLook.ActionButton(T(app.Enabled ? "Integrations.Apps.Disable" : "Integrations.Apps.Enable"), "outline"), Hidden(IntegrationEnabledField, app.Enabled ? "0" : "1"))
						+ (bConfidential ? IntegrationRowForm(id, "/apps/secret", IntegrationClientField, app.ClientId, PortalLook.ActionButton(T("Integrations.Apps.NewSecret"), "ghost")) : String.Empty);
					edit = $"<details class=\"gp-edit\"><summary>{Encode(T("Integrations.Apps.Edit"))}</summary>{PostForm(IntegrationPath(id) + "/apps/update", "gp-form")}{Hidden(IntegrationClientField, app.ClientId)}"
						+ PortalLook.Field("integration-app-name-" + app.ClientId, T("Integrations.Apps.New.Name"), $"type=\"text\" name=\"{IntegrationAppNameField}\" maxlength=\"100\" autocomplete=\"off\" required", app.Name)
						+ RedirectUrisField("integration-app-uris-" + app.ClientId, String.Join('\n', app.RedirectUris))
						+ PortalLook.Submit(T("Integrations.Apps.Save"), narrow: true) + "</form></details>";
				}
				appRows.Append(PortalLook.Row(app.Name,
					$"<code dir=\"ltr\" class=\"gp-key\">{Encode(app.ClientId)}</code>{badges}<span class=\"gp-hint gp-break\" dir=\"ltr\">{Encode(String.Join("  ", app.RedirectUris))}</span><span class=\"gp-row-actions\">{actions}</span>"));
				appRows.Append(edit);
			}
			string appContent = apps.Count == 0 ? PortalLook.Empty("app-window", T("Integrations.Apps.EmptyTitle"), T("Integrations.Apps.EmptyBody"), small: true) : appRows.ToString();
			body.Append(PortalLook.Card(T("Integrations.Apps.Title"), T("Integrations.Apps.Description", apps.Count, IntegrationMembers.MaxMemberApps), appContent));

			if (writable && apps.Count < IntegrationMembers.MaxMemberApps)
			{
				var form = new StringBuilder();
				form.Append(PortalLook.Field("integration-app-id", T("Integrations.Apps.New.ClientId"),
					$"type=\"text\" name=\"{IntegrationClientField}\" minlength=\"3\" maxlength=\"32\" pattern=\"[a-z0-9_]+\" autocomplete=\"off\" autocapitalize=\"off\" spellcheck=\"false\" dir=\"ltr\" required",
					hint: Encode(T("Integrations.Apps.New.ClientIdHint"))));
				form.Append(PortalLook.Field("integration-app-name", T("Integrations.Apps.New.Name"), $"type=\"text\" name=\"{IntegrationAppNameField}\" maxlength=\"100\" autocomplete=\"off\" required", hint: Encode(T("Integrations.Apps.New.NameHint"))));
				form.Append(CultureInfo.InvariantCulture, $"<div class=\"gp-field\"><label for=\"integration-app-type\" class=\"gp-label\">{Encode(T("Integrations.Apps.New.Type"))}</label>");
				form.Append(CultureInfo.InvariantCulture, $"<select id=\"integration-app-type\" class=\"gp-input\" name=\"{IntegrationAppTypeField}\" aria-describedby=\"integration-app-type-hint\">");
				form.Append(CultureInfo.InvariantCulture, $"<option value=\"{OpenIddictConstants.ClientTypes.Confidential}\">{Encode(T("Integrations.Apps.Type.Confidential"))}</option>");
				form.Append(CultureInfo.InvariantCulture, $"<option value=\"{OpenIddictConstants.ClientTypes.Public}\">{Encode(T("Integrations.Apps.Type.Public"))}</option></select>");
				form.Append(CultureInfo.InvariantCulture, $"<p id=\"integration-app-type-hint\" class=\"gp-hint\">{Encode(T("Integrations.Apps.New.TypeHint"))}</p></div>");
				form.Append(RedirectUrisField("integration-app-uris", null));
				body.Append(PostForm(IntegrationPath(id) + "/apps", "gp-form"));
				body.Append(PortalLook.Card(T("Integrations.Apps.New.Title"), T("Integrations.Apps.New.Description"), form.ToString(), PortalLook.Submit(T("Integrations.Apps.New.Submit"), narrow: true, icon: "plus")));
				body.Append("</form>");
			}

			return await AccountDocument(status, user, integration.Name, IntegrationsPath, body.ToString());
		}

		private string RedirectUrisField(string id, string? value)
			=> $"<div class=\"gp-field\"><label for=\"{Encode(id)}\" class=\"gp-label\">{Encode(T("Integrations.Apps.RedirectUris"))}</label>"
				+ $"<textarea id=\"{Encode(id)}\" class=\"gp-input gp-textarea\" name=\"{IntegrationRedirectUrisField}\" rows=\"3\" maxlength=\"2000\" autocomplete=\"off\" spellcheck=\"false\" dir=\"ltr\" aria-describedby=\"{Encode(id)}-hint\" required>{Encode(value)}</textarea>"
				+ $"<p id=\"{Encode(id)}-hint\" class=\"gp-hint\">{Encode(T("Integrations.Apps.New.RedirectUrisHint"))}</p></div>";
	}
}
