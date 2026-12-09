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

using Database;
using GenOnlineService;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GenOnlineService.Tests
{
	public class LegacyMatchFileTests
	{
		private static readonly DateTime Now = new DateTime(2026, 12, 4, 9, 0, 0, DateTimeKind.Utc);

		private static IConfigurationSection MatchData(params (string Key, string? Value)[] values)
		{
			return new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>("MatchData:" + v.Key, v.Value))).Build().GetSection("MatchData");
		}

		[Fact]
		public void ImportedFilesGetTheOldKeyAndTheLegacyStore()
		{
			var files = new List<MemberMetadataModel>
			{
				new MemberMetadataModel { file_name = "match_1234_user_3a0cffdbb6de80ef365cb88fb9eb22e8_replay.rep", file_type = EMetadataFileType.FILE_TYPE_REPLAY },
				new MemberMetadataModel { file_name = "screenshot_loadscreen_23_59.jpg", file_type = EMetadataFileType.FILE_TYPE_SCREENSHOT }
			};

			List<MemberMetadataModel> imported = Import.LegacyFiles(files, 1234, 42, new DateTime(2025, 3, 7, 23, 59, 0, DateTimeKind.Utc));

			Assert.Equal("replays/2025/3/7/match_1234/user_3a0cffdbb6de80ef365cb88fb9eb22e8/match_1234_user_3a0cffdbb6de80ef365cb88fb9eb22e8_replay.rep", imported[0].file_key);
			Assert.Equal("screenshots/2025/3/7/match_1234/user_3a0cffdbb6de80ef365cb88fb9eb22e8/screenshot_loadscreen_23_59.jpg", imported[1].file_key);
			Assert.All(imported, file => Assert.Equal("legacy", file.file_store));
		}

		[Fact]
		public void FilesOfSlotsWithoutAUserGetNoKey()
		{
			var files = new List<MemberMetadataModel> { new MemberMetadataModel { file_name = "screenshot_gameplay_1_2.jpg", file_type = EMetadataFileType.FILE_TYPE_SCREENSHOT } };

			MemberMetadataModel imported = Import.LegacyFiles(files, 1234, -1, new DateTime(2025, 3, 7, 0, 0, 0, DateTimeKind.Utc)).Single();

			Assert.Null(imported.file_key);
			Assert.Null(imported.file_store);
		}

		[Fact]
		public void LegacyFilesLinkToTheirStoreAndNewFilesToTheBucket()
		{
			IConfigurationSection section = MatchData(("s3_public_base_url", "https://new.example/bucket/"), ("stores:legacy:public_base_url", "https://matchdata.playgenerals.online/"));

			Assert.Equal("https://matchdata.playgenerals.online/replays/a.rep", S3CredentialManager.PublicUrl(section, "replays/a.rep", "legacy", Now.AddDays(-1), Now));
			Assert.Equal("https://new.example/bucket/replays/a.rep", S3CredentialManager.PublicUrl(section, "replays/a.rep", null, Now.AddDays(-400), Now));
		}

		[Fact]
		public void LegacyFilesPastTheRetentionHaveNoLink()
		{
			IConfigurationSection section = MatchData(("stores:legacy:public_base_url", "https://matchdata.playgenerals.online"), ("stores:legacy:retention_days", "30"));

			Assert.Equal("https://matchdata.playgenerals.online/replays/a.rep", S3CredentialManager.PublicUrl(section, "replays/a.rep", "legacy", Now.AddDays(-29), Now));
			Assert.Null(S3CredentialManager.PublicUrl(section, "replays/a.rep", "legacy", Now.AddDays(-30), Now));
			Assert.Null(S3CredentialManager.PublicUrl(section, "replays/a.rep", "legacy", null, Now));
		}

		[Fact]
		public void AFileInAnUnconfiguredStoreHasNoLink()
		{
			IConfigurationSection section = MatchData(("s3_public_base_url", "https://new.example/bucket"));

			Assert.Null(S3CredentialManager.PublicUrl(section, "replays/a.rep", "legacy", Now.AddDays(-1), Now));
		}

		[Theory]
		[InlineData(null, true)]
		[InlineData(EMetadataFileStatus.FILE_STATUS_UPLOADED, true)]
		[InlineData(EMetadataFileStatus.FILE_STATUS_ISSUED, false)]
		[InlineData(EMetadataFileStatus.FILE_STATUS_FAILED, false)]
		[InlineData(EMetadataFileStatus.FILE_STATUS_MISSING, false)]
		public void OnlyAFileWhoseUploadArrivedHasALink(EMetadataFileStatus? status, bool linked)
		{
			IConfigurationSection section = MatchData(("s3_public_base_url", "https://new.example/bucket"));
			var file = new MemberMetadataModel { file_name = "a.rep", file_type = EMetadataFileType.FILE_TYPE_REPLAY, file_key = "replays/a.rep", file_status = status };

			Rest.MatchFile shown = Rest.MatchResponse.FileOf(file, Now.AddDays(-1), section, Now);

			Assert.Equal(linked ? "https://new.example/bucket/replays/a.rep" : null, shown.Url);
		}
	}
}
