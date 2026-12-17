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

using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace GenOnlineService.Tests;

public class ForwardedHeadersTests
{
	private static async Task<HttpContext> SendThroughTrustedProxy(Action<HttpRequest> setHeaders)
	{
		IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["TrustedProxies:0"] = "10.202.0.0/16" }).Build();
		ServiceCollection services = new();
		Assert.True(GenOnlineService.Program.TryConfigureForwardedHeaders(services, config));
		ForwardedHeadersOptions options = services.BuildServiceProvider().GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;

		DefaultHttpContext context = new();
		context.Connection.RemoteIpAddress = IPAddress.Parse("10.202.1.5");
		context.Request.Scheme = "http";
		context.Request.Host = new HostString("login.generals.online");
		setHeaders(context.Request);

		ForwardedHeadersMiddleware middleware = new(_ => Task.CompletedTask, NullLoggerFactory.Instance, Options.Create(options));
		await middleware.Invoke(context);
		return context;
	}

	[Fact]
	public async Task AClientCannotChangeTheHostOrPathBaseThroughTheProxy()
	{
		HttpContext context = await SendThroughTrustedProxy(request =>
		{
			request.Headers["X-Forwarded-Host"] = "evil.example";
			request.Headers["X-Forwarded-Prefix"] = "/evil";
		});

		Assert.Equal("login.generals.online", context.Request.Host.Value);
		Assert.Equal(PathString.Empty, context.Request.PathBase);
	}

	[Fact]
	public async Task TheProxyStillSetsTheClientAddressAndScheme()
	{
		HttpContext context = await SendThroughTrustedProxy(request =>
		{
			request.Headers["X-Forwarded-For"] = "203.0.113.7";
			request.Headers["X-Forwarded-Proto"] = "https";
		});

		Assert.Equal(IPAddress.Parse("203.0.113.7"), context.Connection.RemoteIpAddress);
		Assert.Equal("https", context.Request.Scheme);
	}
}
