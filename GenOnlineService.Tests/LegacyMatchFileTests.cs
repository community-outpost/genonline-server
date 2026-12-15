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
