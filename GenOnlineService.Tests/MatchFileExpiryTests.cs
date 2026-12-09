using GenOnlineService.Realtime;
using GenOnlineService.Service;
using Xunit;

namespace GenOnlineService.Tests
{
	public class MatchFileExpiryTests
	{
		private static readonly DateTime Now = new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

		private static MemberMetadataModel Failed() => new MemberMetadataModel
		{
			file_key = "k",
			file_status = EMetadataFileStatus.FILE_STATUS_FAILED,
			file_failure_reason = "timeout",
			file_failure_http_status = 408
		};

		[Fact]
		public void FailedFileFoundInStorageAfterExpiryIsUploaded()
		{
			MemberMetadataModel file = MatchFileUploads.ApplyExpiry(Failed(), new StoredObjectInfo(10, "image/jpeg", "e"), 100, Now);
			Assert.Equal(EMetadataFileStatus.FILE_STATUS_UPLOADED, file.file_status);
			Assert.Equal(10, file.file_size);
			Assert.Null(file.file_failure_reason);
			Assert.Null(file.file_failure_http_status);
		}

		[Fact]
		public void FailedFileMissingFromStorageKeepsItsFailure()
		{
			MemberMetadataModel before = Failed();
			MemberMetadataModel file = MatchFileUploads.ApplyExpiry(before, null, 100, Now);
			Assert.Equal(before, file);
		}

		private static MemberMetadataModel Issued(string name) => new MemberMetadataModel
		{
			file_key = "screenshots/" + name,
			file_name = name,
			file_type = EMetadataFileType.FILE_TYPE_SCREENSHOT,
			file_status = EMetadataFileStatus.FILE_STATUS_ISSUED
		};

		[Fact]
		public void IssuedFileFoundInStorageBeforeExpiryIsUploaded()
		{
			MemberMetadataModel file = MatchFileUploads.ApplyStoredCheck(Issued("m_loadscreen_17_27.jpg"), new StoredObjectInfo(10, "image/jpeg", "e"), 100, Now);
			Assert.Equal(EMetadataFileStatus.FILE_STATUS_UPLOADED, file.file_status);
			Assert.Equal(10, file.file_size);
		}

		[Fact]
		public void IssuedFileNotInStorageBeforeExpiryStaysIssued()
		{
			MemberMetadataModel before = Issued("m_loadscreen_17_27.jpg");
			MemberMetadataModel file = MatchFileUploads.ApplyStoredCheck(before, null, 100, Now);
			Assert.Equal(before, file);
		}

		[Fact]
		public void OnlyWaitingLoadScreensAreCheckedAgain()
		{
			MemberMetadataModel uploaded = Issued("m_loadscreen_17_20.jpg");
			uploaded.file_status = EMetadataFileStatus.FILE_STATUS_UPLOADED;
			var details = new MatchPlayerDetails
			{
				metadata = new List<MemberMetadataModel> { Issued("m_scorescreen_17_30.jpg"), Issued("m_loadscreen_17_27.jpg"), uploaded }
			};
			Assert.Equal(new[] { "m_loadscreen_17_27.jpg" }, Database.MatchHistory.LoadScreensToCheck(details).Select(file => file.file_name));
		}

		[Fact]
		public void IssuedFileMissingFromStorageIsMissing()
		{
			MemberMetadataModel file = MatchFileUploads.ApplyExpiry(new MemberMetadataModel { file_key = "k", file_status = EMetadataFileStatus.FILE_STATUS_ISSUED }, null, 100, Now);
			Assert.Equal(EMetadataFileStatus.FILE_STATUS_MISSING, file.file_status);
		}
	}
}
