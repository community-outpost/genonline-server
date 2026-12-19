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
using System.Text.RegularExpressions;
using GenOnlineService.Api;
using GenOnlineService.Identity;
using GenOnlineService.OpenApi;
using GenOnlineService.Portal.Client;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;

namespace GenOnlineService.Tests
{
	// The portal host serves an /api/v1 route only when the endpoint carries the sign-in cookie mark, so a call the client makes to any other one is a 404 on the live portal
	public class PortalHostRoutesTests
	{
		private sealed record Call(string Verb, string Path);

		private static string ClientSource()
		{
			DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GenServices.sln")))
			{
				dir = dir.Parent;
			}
			Assert.NotNull(dir);
			return File.ReadAllText(Path.Combine(dir!.FullName, "GenOnlineService.Portal.Client", "PortalApi.cs")).Replace("\r\n", "\n");
		}

		private static string ResolveRoute(string expression)
		{
			string text = expression;
			// a path is the constants, the literals and one placeholder for each value
			text = Regex.Replace(text, @"\{PortalRoutes\.(\w+)\}", (System.Text.RegularExpressions.Match m) => (string)typeof(PortalRoutes).GetField(m.Groups[1].Value)!.GetRawConstantValue()!);
			text = Regex.Replace(text, @"PortalRoutes\.(\w+)", (System.Text.RegularExpressions.Match m) => (string)typeof(PortalRoutes).GetField(m.Groups[1].Value)!.GetRawConstantValue()!);
			text = Regex.Replace(text, @"\{[^{}]*\}", "{}");
			text = Regex.Replace(text.Replace("\"", "").TrimStart('$'), @"\s*\+\s*", "");
			int query = text.IndexOf('?');
			// a value glued to a segment is a query or a suffix of the call, not a segment
			return Regex.Replace(query >= 0 ? text[..query] : text, @"(?<=[\w-])\{\}", "");
		}

		private static List<Call> ClientCalls()
		{
			// an inline conditional such as {(archive ? "archive" : "restore")} is one value
			string source = Regex.Replace(ClientSource(), @"\{\([^{}]*\)\}", "{}");
			var calls = new List<Call>();
			foreach (System.Text.RegularExpressions.Match call in Regex.Matches(source, @"\b(GetAsync|Send\w*Async)\b[^(\n]*\(\s*(?:HttpMethod\.(\w+),\s*)?(\$?""(?:[^""\\]|\\.)*""|PortalRoutes\.\w+(?:\s*\+\s*""(?:[^""\\]|\\.)*"")?)"))
			{
				string verb = call.Groups[1].Value == "GetAsync" ? "GET" : call.Groups[2].Value.ToUpperInvariant();
				string path = ResolveRoute(call.Groups[3].Value);
				if (verb.Length > 0 && path.StartsWith("api/v1/", StringComparison.Ordinal))
				{
					calls.Add(new Call(verb, path));
				}
			}
			// the leaderboard path is built by a function, so the scan cannot read it
			calls.Add(new Call("GET", PortalRoutes.Leaderboard));
			return calls;
		}

		private static bool Matches(string template, string path)
		{
			string[] want = template.Split('/');
			string[] have = path.Split('/');
			return want.Length == have.Length && want.Zip(have).All(p => p.First.StartsWith('{') || p.First == p.Second || p.Second == "{}");
		}

		[Fact]
		public void EveryRouteThePortalClientCallsIsServedOnThePortalHost()
		{
			List<Call> calls = ClientCalls().Distinct().ToList();
			Assert.True(calls.Count > 100, "the scan found only " + calls.Count + " calls");

			(string Verb, string Template, EndpointMetadataCollection Metadata)[] endpoints = typeof(ApiPermissionAttribute).Assembly.GetTypes()
				.Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
				.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(m => (Type: t, Method: m)))
				.SelectMany(p => p.Method.GetCustomAttributes<HttpMethodAttribute>().Where(a => a.Template != null).SelectMany(a => a.HttpMethods.Select(verb =>
					(verb, a.Template!.TrimStart('~', '/'), new EndpointMetadataCollection(p.Method.GetCustomAttributes(true).Concat(p.Type.GetCustomAttributes(true)).ToArray())))))
				.ToArray();

			var missing = new List<string>();
			foreach (Call call in calls)
			{
				var found = endpoints.Where(e => e.Verb == call.Verb && Matches(e.Template, call.Path)).ToList();
				if (found.Count == 0)
				{
					missing.Add($"{call.Verb} {call.Path} has no controller action");
				}
				else if (found.Any(e => !HostSplit.HostsOf(new PathString("/" + call.Path.Replace("{}", "1")), new Endpoint(null, e.Metadata, "test")).HasFlag(SiteHosts.Portal)))
				{
					missing.Add($"{call.Verb} {call.Path} is not served on the portal host");
				}
			}
			Assert.True(missing.Count == 0, String.Join("\n", missing.Distinct()));
		}

		[Theory]
		[InlineData("/api")]
		[InlineData("/api/")]
		[InlineData(ApiDocs.ViewerPath)]
		[InlineData(ApiDocs.ViewerPath + "/")]
		[InlineData(ApiDocs.DocumentPath)]
		[InlineData(ApiDocs.DocumentYamlPath)]
		public void TheApiDocsAreServedOnThePortalAndTheApiHost(string path)
		{
			SiteHosts hosts = HostSplit.HostsOf(new PathString(path), null);
			Assert.True(hosts.HasFlag(SiteHosts.Portal));
			Assert.True(hosts.HasFlag(SiteHosts.Api));
			Assert.False(hosts.HasFlag(SiteHosts.Login));
		}
	}
}
