using GenOnlineService.Contracts;
using GenOnlineService.Identity;
using GenOnlineService.Realtime;
using GenOnlineService.Rest;
using Microsoft.Extensions.Configuration;
using System.Text.Json;
using Xunit;

namespace GenOnlineService.Tests
{
	public class ReplayGenerationsTests
	{
		private const string ZeroHour = "genonline_zerohour";

		private static RegisteredClient Client(string clientID, string kind) => new(1, clientID, kind, "zerohour", true, true, null, []);

		private static (ReplayGenerations Generations, IConfigurationRoot Config) Create(RegisteredClient? client = null, params (string Release, string ExeCrc, string IniCrc, string Generation)[] entries)
		{
			List<KeyValuePair<string, string?>> settings = [];
			for (int i = 0; i < entries.Length; i++)
			{
				string prefix = $"ReplayGenerations:{ZeroHour}:{i}:";
				settings.Add(new(prefix + "release", entries[i].Release));
				settings.Add(new(prefix + "exe_crc", entries[i].ExeCrc));
				settings.Add(new(prefix + "ini_crc", entries[i].IniCrc));
				settings.Add(new(prefix + "generation", entries[i].Generation));
			}
			IConfigurationRoot config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
			RegisteredClient registered = client ?? Client(ZeroHour, ClientKinds.Game);
			return (new ReplayGenerations(config, id => id == registered.ClientID ? registered : null), config);
		}

		[Fact]
		public void EveryEntryOfTheClientIsServed()
		{
			(ReplayGenerations generations, _) = Create(null, ("2026.12.4", "1A2B3C4D", "37971BE8", "3"), ("2026.12.5", "366bd4f4", "37971BE8", "3"));

			Result<ReplayGenerationsResponse> result = generations.Get(ZeroHour);

			Assert.True(result.Ok);
			Assert.Equal(ZeroHour, result.Data!.Client);
			Assert.Equal(
			[
				new ReplayGeneration { Release = "2026.12.4", ExeCrc = 0x1A2B3C4D, IniCrc = 0x37971BE8, Generation = 3 },
				new ReplayGeneration { Release = "2026.12.5", ExeCrc = 0x366BD4F4, IniCrc = 0x37971BE8, Generation = 3 }
			], result.Data.Entries);
		}

		[Fact]
		public void TheResponseUsesTheNamesOfTheApi()
		{
			(ReplayGenerations generations, _) = Create(null, ("2026.12.5", "366BD4F4", "37971BE8", "3"));

			string json = JsonSerializer.Serialize(generations.Get(ZeroHour).Data, RealtimeJson.Create());

			Assert.Equal("{\"client\":\"genonline_zerohour\",\"entries\":[{\"release\":\"2026.12.5\",\"exe_crc\":913036532,\"ini_crc\":932649960,\"generation\":3}]}", json);
		}

		[Fact]
		public void WithoutEntriesTheListIsEmpty()
		{
			(ReplayGenerations generations, _) = Create();

			Result<ReplayGenerationsResponse> result = generations.Get(ZeroHour);

			Assert.True(result.Ok);
			Assert.Empty(result.Data!.Entries);
		}

		[Theory]
		[InlineData("", "366BD4F4", "37971BE8", "3")]
		[InlineData("2026.12.5", "366BD4F", "37971BE8", "3")]
		[InlineData("2026.12.5", "913036532", "37971BE8", "3")]
		[InlineData("2026.12.5", "366BD4F4", "3797XBE8", "3")]
		[InlineData("2026.12.5", "366BD4F4", "37971BE8", "-1")]
		[InlineData("2026.12.5", "366BD4F4", "37971BE8", "three")]
		public void AMalformedEntryIsSkipped(string release, string exeCrc, string iniCrc, string generation)
		{
			(ReplayGenerations generations, _) = Create(null, (release, exeCrc, iniCrc, generation), ("2026.12.4", "1A2B3C4D", "37971BE8", "3"));

			Result<ReplayGenerationsResponse> result = generations.Get(ZeroHour);

			Assert.Equal("2026.12.4", Assert.Single(result.Data!.Entries).Release);
		}

		[Fact]
		public void ABuildWithTwoGenerationsIsDropped()
		{
			(ReplayGenerations generations, _) = Create(null,
				("2026.12.4", "1A2B3C4D", "37971BE8", "3"),
				("2026.12.5", "366BD4F4", "37971BE8", "3"),
				("2026.12.5-again", "366BD4F4", "37971BE8", "4"));

			Result<ReplayGenerationsResponse> result = generations.Get(ZeroHour);

			Assert.Equal("2026.12.4", Assert.Single(result.Data!.Entries).Release);
		}

		[Fact]
		public void TheSameBuildListedTwiceWithOneGenerationStays()
		{
			(ReplayGenerations generations, _) = Create(null, ("2026.12.5", "366BD4F4", "37971BE8", "3"), ("2026.12.5", "366BD4F4", "37971BE8", "3"));

			Assert.Equal(2, generations.Get(ZeroHour).Data!.Entries.Count);
		}

		[Fact]
		public void AChangeOfTheSettingsIsServed()
		{
			(ReplayGenerations generations, IConfigurationRoot config) = Create(null, ("2026.12.5", "366BD4F4", "37971BE8", "3"));
			Assert.Single(generations.Get(ZeroHour).Data!.Entries);

			config[$"ReplayGenerations:{ZeroHour}:0:generation"] = "4";

			Assert.Equal(4, Assert.Single(generations.Get(ZeroHour).Data!.Entries).Generation);
		}

		[Fact]
		public void OnlyAnEnabledGameClientHasGenerations()
		{
			(ReplayGenerations launcher, _) = Create(Client(ZeroHour, ClientKinds.Launcher));
			(ReplayGenerations game, _) = Create();

			Assert.Equal(ErrorCodes.NotFound, launcher.Get(ZeroHour).Code);
			Assert.Equal(ErrorCodes.NotFound, game.Get("genonline_unknown").Code);
			Assert.Equal(ErrorCodes.InvalidArgument, game.Get(null).Code);
		}
	}
}
