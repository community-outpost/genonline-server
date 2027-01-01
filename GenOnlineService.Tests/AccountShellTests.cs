using GenOnlineService.Identity;
using Xunit;

namespace GenOnlineService.Tests;

public class AccountShellTests
{
	// a footer below the sidebar cuts the sidebar off
	[Fact]
	public void TheFooterSitsBesideTheSidebarUnderTheContent()
	{
		string page = PortalLook.AppDocument("Profile", new AccountShell("Player", "#0001", "1", "Player", false, String.Empty),
			[("/profile", "Profile", "user")], "/profile", "<p>Body</p>", site: new PortalSite([], "https://example.test/terms", null, null));

		Assert.Matches("</nav><div class=\"gp-body-main\"><main id=\"content\".*</main><footer class=\"gp-footer\">.*</footer></div></div></div></body>", page);
	}
}
