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

using GenOnlineService.Rest;
using Microsoft.AspNetCore.Mvc;
using System.Globalization;
using System.Net;
using System.Text;

namespace GenOnlineService.Identity
{
	// A play ban leaves the website open, so a banned player signs in here to appeal
	public sealed partial class AccountsController
	{
		public const string AppealsPath = "/profile/appeals";
		private const string AppealTextField = "text";

		[HttpGet("~" + AppealsPath)]
		public async Task<IActionResult> AppealsPage([FromQuery(Name = AnswerField)] string? answer)
		{
			(User? user, IActionResult? redirect) = await SocialUser(AppealsPath);
			return user == null ? redirect! : await AppealsView(200, user, answer, 0, null);
		}

		[HttpPost("~" + AppealsPath + "/{sanctionID:long}")]
		public async Task<IActionResult> AppealSend(long sanctionID, [FromForm(Name = AppealTextField)] string? text)
		{
			if (!await ValidForm())
			{
				return Expired();
			}
			(User? user, IActionResult? redirect) = await SocialUser(AppealsPath);
			if (user == null)
			{
				return redirect!;
			}

			string trimmed = text?.Trim() ?? "";
			if (trimmed.Length == 0 || trimmed.Length > Database.Appeals.MaxTextLength)
			{
				return await AppealsView(400, user, "text", sanctionID, text);
			}
			AppealOutcome outcome;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				(outcome, _) = await Database.Appeals.Open(db, user.ID, sanctionID, trimmed, DateTime.UtcNow);
			}
			string code = outcome switch
			{
				AppealOutcome.Done => "sent",
				AppealOutcome.AlreadyAppealed => "exists",
				_ => "closed"
			};
			return LocalRedirect($"{AppealsPath}?{AnswerField}={code}");
		}

		private async Task<ContentResult> AppealsView(int status, User user, string? code, long typedFor, string? typed)
		{
			MySanctionsResponse mine;
			await using (AppDbContext db = await m_dbFactory.CreateDbContextAsync())
			{
				mine = await MeAppealsController.SanctionsOf(db, user.ID, DateTime.UtcNow);
			}

			var body = new StringBuilder();
			string? answer = code switch
			{
				"sent" => T("Appeals.Done.Sent"),
				"exists" => T("Appeals.Error.Exists"),
				"closed" => T("Appeals.Error.Closed"),
				"text" => T("Appeals.Error.Text", Database.Appeals.MaxTextLength),
				_ => null
			};
			if (answer != null)
			{
				body.Append(PortalLook.Alert(answer, success: code == "sent"));
			}
			body.Append(PortalLook.Intro(T("Appeals.Intro")));
			if (mine.Sanctions.Count == 0)
			{
				body.Append(PortalLook.Card(T("Appeals.List.Title"), T("Appeals.List.Description"), PortalLook.Empty("gavel", T("Appeals.EmptyTitle"), T("Appeals.EmptyBody"))));
			}
			foreach (MySanctionResponse sanction in mine.Sanctions)
			{
				body.Append(AppealCard(sanction, sanction.Id == typedFor ? typed : null));
			}
			return await AccountDocument(status, user, T("Appeals.Title"), AppealsPath, body.ToString());
		}

		private string AppealCard(MySanctionResponse sanction, string? typed)
		{
			string Encode(string? text) => WebUtility.HtmlEncode(text ?? String.Empty);
			var content = new StringBuilder();
			string state = !sanction.Active ? T("Appeals.Ended") : sanction.ExpiresAt is DateTime until ? T("Appeals.Until", Day(until)) : T("Appeals.Permanent");
			content.Append(PortalLook.Row(T("Appeals.Status"), PortalLook.Badge(state, muted: !sanction.Active)));
			if (sanction.Reason != null)
			{
				content.Append(PortalLook.Row(T("Appeals.Reason"), $"<bdi>{Encode(sanction.Reason)}</bdi>"));
			}

			if (sanction.Appeal is AppealResponse appeal)
			{
				content.Append(PortalLook.Row(T("Appeals.Appeal"), PortalLook.Badge(T("Appeals.Outcome." + appeal.Status), muted: appeal.Status == AppealStatuses.Upheld)));
				content.Append(PortalLook.Row(T("Appeals.YourText"), $"<bdi>{Encode(appeal.Text)}</bdi>"));
				if (appeal.DecisionReason != null)
				{
					content.Append(PortalLook.Row(T("Appeals.Answer"), $"<bdi>{Encode(appeal.DecisionReason)}</bdi>"));
				}
			}
			else if (sanction.CanAppeal)
			{
				string id = "appeal-" + sanction.Id.ToString(CultureInfo.InvariantCulture);
				content.Append(PostForm(AppealsPath + "/" + sanction.Id.ToString(CultureInfo.InvariantCulture), "gp-form"));
				content.Append(CultureInfo.InvariantCulture, $"<div class=\"gp-field\"><label for=\"{id}\" class=\"gp-label\">{Encode(T("Appeals.Field.Text"))}</label>"
					+ $"<textarea id=\"{id}\" class=\"gp-input gp-textarea\" name=\"{AppealTextField}\" rows=\"5\" maxlength=\"{Database.Appeals.MaxTextLength}\" required aria-describedby=\"{id}-hint\">{Encode(typed)}</textarea>"
					+ $"<p id=\"{id}-hint\" class=\"gp-hint\">{Encode(T("Appeals.Field.Hint", Database.Appeals.MaxTextLength))}</p></div>");
				content.Append(PortalLook.Submit(T("Appeals.Submit"), narrow: true)).Append("</form>");
			}
			else
			{
				content.Append(PortalLook.Muted(Encode(T("Appeals.Error.Closed"))));
			}
			return PortalLook.Card(T("Appeals.Type." + sanction.Type) + " · " + Day(sanction.CreatedAt), T("Appeals.Card." + sanction.Type), content.ToString());
		}
	}
}
