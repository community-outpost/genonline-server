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

using System.Text.RegularExpressions;
using Xunit;

namespace GenOnlineService.Tests
{
	public class RestBoundaryTests
	{
		// A measured count, not a target: the REST, identity and API files that still name the realtime namespace. Most call
		// the realtime action classes or use its message types, which both transports share. Lower the number as they move.
		private const int FilesLeft = 39;

		[Fact]
		public void TheContractsNameNoTransport()
		{
			DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GenServices.sln")))
			{
				dir = dir.Parent;
			}
			Assert.NotNull(dir);

			// the message types both transports send: they may not depend on either transport
			Regex transport = new(@"\bGenOnlineService\.(Realtime|Rest|Api|Identity)\b");
			string[] files = Directory.GetFiles(Path.Combine(dir!.FullName, "GenOnlineService", "Contracts"), "*.cs");
			Assert.NotEmpty(files);
			string[] naming = files.Where(file => transport.IsMatch(File.ReadAllText(file))).Select(Path.GetFileName).ToArray()!;
			Assert.True(naming.Length == 0, "Contracts names a transport in " + String.Join(", ", naming));
		}

		[Fact]
		public void NoNewRestFileNamesRealtime()
		{
			DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GenServices.sln")))
			{
				dir = dir.Parent;
			}
			Assert.NotNull(dir);

			Regex realtime = new(@"\bGenOnlineService\.Realtime\b");
			int files = new[] { "Rest", "Identity", "Api" }
				.SelectMany(folder => Directory.GetFiles(Path.Combine(dir!.FullName, "GenOnlineService", folder), "*.cs", SearchOption.AllDirectories))
				.Count(file => realtime.IsMatch(File.ReadAllText(file)));

			Assert.True(files <= FilesLeft, $"{files} REST files name GenOnlineService.Realtime, {FilesLeft} allowed: put what both transports need outside Realtime");
			Assert.True(files == FilesLeft, $"{files} REST files name GenOnlineService.Realtime: lower FilesLeft to {files}");
		}
	}
}
