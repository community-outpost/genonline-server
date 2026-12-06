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

using GenOnlineService.Service;

namespace GenOnlineService
{
	// "match-files publish" makes the stored match files readable through their public links
	public static class MatchFilesCli
	{
		private const string Usage =
			"Usage:\n"
			+ "  GenOnlineService match-files publish [--prefix <key prefix>]\n"
			+ "The prefix defaults to screenshots/.";

		public static async Task<int> Run(string[] args)
		{
			string prefix = "screenshots/";
			if (args.Length < 2 || args[1] != "publish")
			{
				Console.Error.WriteLine(Usage);
				return 2;
			}
			for (int i = 2; i < args.Length; i++)
			{
				if (args[i] == "--prefix" && i + 1 < args.Length)
				{
					prefix = args[++i];
					continue;
				}
				Console.Error.WriteLine($"Unknown option or missing value: {args[i]}{Environment.NewLine}{Usage}");
				return 2;
			}

			Program.g_Config = Program.OpenConfiguration();
			S3CredentialManager.Initialize();
			IMatchDataStore? store = S3CredentialManager.Store;
			if (store == null)
			{
				Console.Error.WriteLine("MatchData:upload_match_data is false, so there is no match file storage.");
				return 1;
			}

			MatchFileUploads.PublishResult result = await MatchFileUploads.PublishAllAsync(store, prefix);
			foreach (string key in result.Failed)
			{
				Console.Error.WriteLine($"Failed: {key}");
			}
			Console.WriteLine($"Published {result.Published} files under {prefix}, {result.Failed.Count} failed.");
			return result.Failed.Count == 0 ? 0 : 1;
		}
	}
}
