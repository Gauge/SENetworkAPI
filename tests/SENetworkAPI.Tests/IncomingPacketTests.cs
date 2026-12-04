using System;
using System.Collections.Generic;
using SEStubs;
using VRage;
using VRage.Utils;
using Xunit;

namespace SENetworkAPI.Tests
{
	/// <summary>
	/// HandleIncomingPacket: the single entry point for everything arriving on
	/// the mod's communication channel.
	/// </summary>
	public class IncomingPacketTests : NetworkTestBase
	{
		[Fact]
		public void CommandPacket_InvokesTheRegisteredCallback()
		{
			NetworkAPI api = GivenClient();
			ulong sender = 0;
			string command = null;
			byte[] payload = null;
			api.RegisterNetworkCommand("update", (s, c, d, t) => { sender = s; command = c; payload = d; });

			Receive(EncodeCommandPacket("update", data: new byte[] { 4, 5, 6 }, from: 77));

			Assert.Equal(77UL, sender);
			Assert.Equal("update", command);
			Assert.Equal(new byte[] { 4, 5, 6 }, payload);
		}

		[Fact]
		public void CommandPacket_MatchesOnTheFirstWord_ButPassesTheWholeString()
		{
			NetworkAPI api = GivenClient();
			string received = null;
			api.RegisterNetworkCommand("give", (s, c, d, t) => received = c);

			Receive(EncodeCommandPacket("give steel 100"));

			Assert.Equal("give steel 100", received);
		}

		[Theory]
		[InlineData("update")]
		[InlineData("Update")]
		[InlineData("UPDATE")]
		public void CommandLookupIsCaseInsensitive(string sentAs)
		{
			NetworkAPI api = GivenClient();
			bool invoked = false;
			api.RegisterNetworkCommand("update", (s, c, d, t) => invoked = true);

			Receive(EncodeCommandPacket(sentAs));

			Assert.True(invoked);
		}

		[Fact]
		public void CommandPacket_ForAnUnregisteredCommand_IsIgnoredWithoutThrowing()
		{
			GivenClient();

			Exception thrown = Record.Exception(() => Receive(EncodeCommandPacket("nobody-listens")));

			Assert.Null(thrown);
		}

		[Fact]
		public void CommandPacket_RaisesOnCommandRecived()
		{
			NetworkAPI api = GivenClient();
			long ticks = new DateTime(2024, 5, 1, 12, 0, 0, DateTimeKind.Utc).Ticks;
			ulong sender = 0;
			string command = null;
			DateTime stamp = default(DateTime);
			api.OnCommandRecived += (s, c, d, t) => { sender = s; command = c; stamp = t; };

			Receive(EncodeCommandPacket("ping", from: 42, timestamp: ticks));

			Assert.Equal(42UL, sender);
			Assert.Equal("ping", command);
			Assert.Equal(ticks, stamp.Ticks);
		}

		[Fact]
		public void OnCommandRecived_FiresEvenWhenNoCallbackIsRegistered()
		{
			NetworkAPI api = GivenClient();
			bool raised = false;
			api.OnCommandRecived += (s, c, d, t) => raised = true;

			Receive(EncodeCommandPacket("unknown"));

			Assert.True(raised);
		}

		[Fact]
		public void MessageOnlyPacket_IsShownInChatOnAClient()
		{
			GivenClient();

			Receive(EncodeCommandPacket(message: "server says hi"));

			Assert.Single(Game.ShownMessages);
			Assert.Equal(ModName, Game.ShownMessages[0].Sender);
			Assert.Equal("server says hi", Game.ShownMessages[0].Text);
		}

		[Fact]
		public void MessageOnlyPacket_DoesNotRaiseOnCommandRecived()
		{
			NetworkAPI api = GivenClient();
			bool raised = false;
			api.OnCommandRecived += (s, c, d, t) => raised = true;

			Receive(EncodeCommandPacket(message: "chatter"));

			Assert.False(raised);
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void ClientMessageOnlyPacket_IsIgnoredByTheServer(bool dedicated)
		{
			if (dedicated) GivenDedicatedServer();
			else GivenServer();
			Game.ClearTraffic();

			Receive(EncodeCommandPacket(message: "hello"));

			Assert.Empty(Game.ShownMessages);
			Assert.Empty(Game.Sent);
		}

		[Fact]
		public void ClientPacketWithMessageAndCommand_StillRunsTheCommand()
		{
			NetworkAPI api = GivenServer();
			ulong sender = 0;
			api.RegisterNetworkCommand("update", (s, c, d, t) => sender = s);

			Receive(EncodeCommandPacket("update", message: "updating", from: HostId));

			Assert.Equal(ClientId, sender);
			Assert.Empty(Game.ShownMessages);
			Assert.Empty(Game.Sent);
		}

		[Fact]
		public void ClientDoesNotRelayMessages()
		{
			GivenClient();
			Game.ClearTraffic();

			Receive(EncodeCommandPacket(message: "hello"));

			Assert.Empty(Game.Sent);
		}

		[Fact]
		public void WhitespaceOnlyMessage_IsNeitherShownNorRelayed()
		{
			GivenServer();
			Game.ClearTraffic();

			Receive(EncodeCommandPacket(message: "   "));

			Assert.Empty(Game.ShownMessages);
			Assert.Empty(Game.Sent);
		}

		[Fact]
		public void PacketWithBothMessageAndCommand_DoesBoth()
		{
			NetworkAPI api = GivenClient();
			bool invoked = false;
			api.RegisterNetworkCommand("update", (s, c, d, t) => invoked = true);

			Receive(EncodeCommandPacket("update", message: "updating"));

			Assert.True(invoked);
			Assert.Single(Game.ShownMessages);
		}

		[Fact]
		public void APacketWithNoCommandString_DeliversNothingEvenWhenItCarriesData()
		{
			// `null` command strings are reserved for chat relays, and there is
			// no way to register a handler for them -- RegisterNetworkCommand
			// rejects null. Data sent this way is unreachable.
			NetworkAPI api = GivenClient();
			bool anyCallback = false;
			bool anyEvent = false;
			api.RegisterNetworkCommand("update", (s, c, d, t) => anyCallback = true);
			api.OnCommandRecived += (s, c, d, t) => anyEvent = true;

			Receive(EncodeCommandPacket(null, data: new byte[] { 1, 2, 3 }));

			Assert.False(anyCallback);
			Assert.False(anyEvent);
		}

		[Fact]
		public void CompressedPacket_IsDecompressedBeforeDispatch()
		{
			NetworkAPI api = GivenClient();
			byte[] big = new byte[200000];
			for (int i = 0; i < big.Length; i++)
			{
				big[i] = (byte)(i % 251);
			}

			byte[] received = null;
			api.RegisterNetworkCommand("bulk", (s, c, d, t) => received = d);

			Receive(EncodeCommandPacket("bulk", data: big, compress: true));

			Assert.Equal(big, received);
			Assert.Equal(1, MyCompression.DecompressCallCount);
		}

		[Theory]
		[InlineData(false, 0)]
		[InlineData(true, 0)]
		[InlineData(true, 1)]
		public void OversizedCompressedClientPacket_IsDroppedBeforeDecompression(bool isProperty, int batchFormat)
		{
			NetworkAPI api = GivenServer();
			NetworkAPI.LogNetworkTraffic = true;
			MyLog.Default.Clear();
			int calls = 0;
			api.RegisterNetworkCommand("bulk", (s, c, d, t) => calls++);
			Command cmd = new Command
			{
				CommandString = isProperty ? null : "bulk",
				IsCompressed = true,
				IsProperty = isProperty,
				BatchFormat = batchFormat,
				Data = MyCompression.Compress(new byte[1024 * 1024 + 1]),
			};

			Receive(StubSerializer.Serialize(cmd));

			Assert.Equal(0, MyCompression.DecompressCallCount);
			Assert.Equal(0, calls);
			Assert.Empty(MyLog.Default.Entries);
		}

		[Theory]
		[InlineData(true, 1024 * 1024)]
		[InlineData(false, 1024 * 1024 + 1)]
		public void CompressedPackets_AtTheClientLimitOrFromTheServer_AreDelivered(bool receiveOnServer, int size)
		{
			NetworkAPI api = receiveOnServer ? (NetworkAPI)GivenServer() : GivenClient();
			byte[] received = null;
			api.RegisterNetworkCommand("bulk", (s, c, d, t) => received = d);

			Receive(EncodeCommandPacket("bulk", data: new byte[size], compress: true));

			Assert.Equal(size, received.Length);
		}

		[Fact]
		public void MalformedCompressedClientPackets_AreDroppedWithoutLogging()
		{
			NetworkAPI api = GivenServer();
			NetworkAPI.LogNetworkTraffic = true;
			MyLog.Default.Clear();
			bool invoked = false;
			api.RegisterNetworkCommand("bulk", (s, c, d, t) => invoked = true);
			byte[] corrupt = MyCompression.Compress(new byte[] { 1, 2, 3 });
			corrupt[sizeof(int)] = 0; // Corrupt the first GZip header byte.

			foreach (byte[] data in new[] { null, new byte[] { 1, 2, 3 }, corrupt })
			{
				Receive(StubSerializer.Serialize(new Command { CommandString = "bulk", IsCompressed = true, Data = data }));
			}

			Assert.False(invoked);
			Assert.Empty(MyLog.Default.Entries);
		}

		[Fact]
		public void MalformedPacket_IsSwallowedAndLogged()
		{
			GivenClient();
			Game.Utilities.FailDeserializeFor = t => t == typeof(Command);

			Exception thrown = Record.Exception(() => Receive(new byte[] { 1, 2, 3 }));

			Assert.Null(thrown);
			Assert.True(LoggedError("Failure in message processing"));
		}

		[Fact]
		public void ThrowingCallback_IsContainedAndDoesNotAbandonTheRestOfThePacket()
		{
			// A mod callback that throws must not take down the message pump,
			// and must not stop the work queued behind it either.
			NetworkAPI api = GivenClient();
			bool eventRan = false;
			api.OnCommandRecived += (s, c, d, t) => eventRan = true;
			api.RegisterNetworkCommand("boom", (s, c, d, t) => { throw new InvalidOperationException("mod bug"); });

			Exception thrown = Record.Exception(() => Receive(EncodeCommandPacket("boom", message: "still shown")));

			Assert.Null(thrown);
			Assert.True(LoggedError("threw"));
			Assert.True(eventRan);
			Assert.Single(Game.ShownMessages);
		}

		[Fact]
		public void AThrowingEventSubscriber_DoesNotStopTheRegisteredCallback()
		{
			NetworkAPI api = GivenClient();
			bool callbackRan = false;
			api.OnCommandRecived += (s, c, d, t) => { throw new InvalidOperationException("mod bug"); };
			api.RegisterNetworkCommand("ping", (s, c, d, t) => callbackRan = true);

			Receive(EncodeCommandPacket("ping"));

			Assert.True(callbackRan);
			Assert.True(LoggedError("OnCommandRecived"));
		}

		[Fact]
		public void ACorruptTimestampDoesNotCostUsThePacket()
		{
			// Timestamp is whatever the sender wrote, and DateTime's constructor
			// throws outside its range.
			NetworkAPI api = GivenClient();
			bool invoked = false;
			DateTime received = default(DateTime);
			api.RegisterNetworkCommand("ping", (s, c, d, t) => { invoked = true; received = t; });

			Receive(EncodeCommandPacket("ping", timestamp: long.MinValue));

			Assert.True(invoked);
			Assert.Equal(DateTime.MinValue, received);
			Assert.False(LoggedError("Failure in message processing"));
		}

		[Fact]
		public void AnAbsurdlyLargeTimestampIsClamped()
		{
			NetworkAPI api = GivenClient();
			DateTime received = default(DateTime);
			api.RegisterNetworkCommand("ping", (s, c, d, t) => received = t);

			Receive(EncodeCommandPacket("ping", timestamp: long.MaxValue));

			Assert.Equal(DateTime.MaxValue, received);
		}

		[Fact]
		public void AnEmptyPacketDoesNothing()
		{
			// Another mod sharing the channel should not fill the log with
			// stack traces. An empty payload decodes to a command with every
			// field at its default, which reaches no handler.
			NetworkAPI api = GivenClient();
			bool anything = false;
			api.OnCommandRecived += (s, c, d, t) => anything = true;

			Exception thrown = Record.Exception(() => Receive(new byte[0]));

			Assert.Null(thrown);
			Assert.False(anything);
			Assert.Empty(Game.ShownMessages);
			Assert.False(LoggedError("Failure in message processing"));
		}

		[Fact]
		public void APacketThatDecodesToNothingIsIgnoredQuietly()
		{
			// The game ships its own protobuf fork; if it ever hands back null
			// rather than an empty command, that must not be a crash.
			NetworkAPI api = GivenClient();
			bool anything = false;
			api.OnCommandRecived += (s, c, d, t) => anything = true;
			Game.Utilities.ReturnNullFor = t => t == typeof(Command);

			Exception thrown = Record.Exception(() => Receive(EncodeCommandPacket("ping")));

			Assert.Null(thrown);
			Assert.False(anything);
			Assert.False(LoggedError("Failure in message processing"));
		}

		[Fact]
		public void PacketsOnAnotherComId_AreNotDelivered()
		{
			NetworkAPI api = GivenClient();
			bool invoked = false;
			api.RegisterNetworkCommand("update", (s, c, d, t) => invoked = true);

			Game.Multiplayer.Deliver(9999, EncodeCommandPacket("update"));

			Assert.False(invoked);
		}

		[Fact]
		public void LogNetworkTraffic_RecordsTheTransmissionEnvelope()
		{
			GivenClient();
			NetworkAPI.LogNetworkTraffic = true;

			Receive(EncodeCommandPacket("ping", from: 5));

			Assert.True(LoggedInfo("TRANSMISSION RECIEVED"));
			Assert.True(LoggedInfo("Command ID: ping"));
			Assert.True(LoggedInfo("END"));
		}
	}
}
