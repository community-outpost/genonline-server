using GenOnlineService.Realtime;
using GenOnlineService.Service;
using Xunit;

namespace GenOnlineService.Tests
{
	public class MatchFilePublishTests
	{
		private sealed class AclStore(params string[] keys) : IMatchDataStore
		{
			public List<string> Public { get; } = [];

			public HashSet<string> Refused { get; } = [];

			public Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken = default) =>
				Task.FromResult<IReadOnlyList<string>>(keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList());

			public Task<StoredObjectInfo?> HeadAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<StoredObjectInfo?>(null);

			public Task<StoredObject?> GetAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<StoredObject?>(null);

			public Task PutAsync(string key, StoredObject value, CancellationToken cancellationToken = default) => Task.CompletedTask;

			public Task DeleteAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;

			public Task MakePublicAsync(string key, CancellationToken cancellationToken = default)
			{
				if (Refused.Contains(key))
				{
					throw new InvalidOperationException("refused");
				}
				Public.Add(key);
				return Task.CompletedTask;
			}
		}

		[Fact]
		public async Task AFileTheStorageConfirmsBecomesPublic()
		{
			var store = new AclStore();
			await MatchFileUploads.PublishIfVerifiedAsync(store, "screenshots/a_loadscreen_1.jpg", EMetadataFileStatus.FILE_STATUS_ISSUED, EMetadataFileStatus.FILE_STATUS_UPLOADED);
			Assert.Equal(["screenshots/a_loadscreen_1.jpg"], store.Public);
		}

		[Fact]
		public async Task AFileThatIsNotVerifiedOrWasVerifiedBeforeStaysUntouched()
		{
			var store = new AclStore();
			await MatchFileUploads.PublishIfVerifiedAsync(store, "a", EMetadataFileStatus.FILE_STATUS_ISSUED, EMetadataFileStatus.FILE_STATUS_MISSING);
			await MatchFileUploads.PublishIfVerifiedAsync(store, "b", EMetadataFileStatus.FILE_STATUS_ISSUED, EMetadataFileStatus.FILE_STATUS_FAILED);
			await MatchFileUploads.PublishIfVerifiedAsync(store, "c", EMetadataFileStatus.FILE_STATUS_UPLOADED, EMetadataFileStatus.FILE_STATUS_UPLOADED);
			Assert.Empty(store.Public);
		}

		[Fact]
		public async Task AnAclTheStorageRefusesDoesNotFailTheVerification()
		{
			var store = new AclStore();
			store.Refused.Add("a");
			await MatchFileUploads.PublishIfVerifiedAsync(store, "a", EMetadataFileStatus.FILE_STATUS_ISSUED, EMetadataFileStatus.FILE_STATUS_UPLOADED);
			Assert.Empty(store.Public);
		}

		[Fact]
		public async Task PublishAllCoversEveryFileUnderThePrefixAndListsTheFailures()
		{
			var store = new AclStore("screenshots/1_loadscreen.jpg", "screenshots/2_gameplay.jpg", "screenshots/3_gameplay.jpg", "replays/1.rep");
			store.Refused.Add("screenshots/3_gameplay.jpg");

			MatchFileUploads.PublishResult result = await MatchFileUploads.PublishAllAsync(store, "screenshots/");

			Assert.Equal(2, result.Published);
			Assert.Equal(["screenshots/3_gameplay.jpg"], result.Failed);
			Assert.Equal(["screenshots/1_loadscreen.jpg", "screenshots/2_gameplay.jpg"], store.Public);
		}
	}
}
