using System;
using System.Collections.Generic;
using System.Linq;
using SEStubs;
using Sandbox.Game.Entities;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRageMath;
using Xunit;

namespace SENetworkAPI.Tests
{
	/// <summary>
	/// Reproducers for bugs found during the SENetworkAPI review.
	/// Marked skipped until the corresponding fixes are decided on.
	/// </summary>
	public class ReviewFindingsTests : NetworkTestBase
	{
		private class TestSessionComponent : MySessionComponentBase { }

		[Fact]
		public void LegacyPropertiesBatch_WithExcessiveDuplicateFetches_ShouldBeCappedAndDeduplicated()
		{
			GivenServer();
			NetSync<byte[]> property = new NetSync<byte[]>(new TestSessionComponent(), TransferType.ServerToClient, new byte[256], syncOnLoad: false);
			int fetchCallbacks = 0;
			property.BeforeFetchRequestResponse += _ => fetchCallbacks++;
			Game.ClearTraffic();

			const int duplicateCount = NetSync.MaxUpdatesPerPacket + 100;
			List<SyncData> fetches = new List<SyncData>(duplicateCount);
			for (int i = 0; i < duplicateCount; i++)
			{
				fetches.Add(new SyncData { Id = property.Id, EntityId = 0, SyncType = SyncType.Fetch });
			}

			byte[] packet = StubSerializer.Serialize(new Command {
				IsProperty = true,
				Properties = fetches,
				Timestamp = DateTime.UtcNow.Ticks,
			});

			Receive(packet, senderId: ClientId, fromServer: false);
			Game.NextFrame();

			Assert.True(fetchCallbacks <= 1, $"Expected at most 1 fetch callback after capping/deduping, got {fetchCallbacks}.");
		}

		[Fact]
		public void DuplicateFetchesWithinLimit_AreDeduplicatedPerPropertyAndSender()
		{
			GivenServer();
			NetSync<int> property = new NetSync<int>(new TestSessionComponent(), TransferType.ServerToClient, 7, syncOnLoad: false);
			int fetchCallbacks = 0;
			property.BeforeFetchRequestResponse += _ => fetchCallbacks++;
			Game.ClearTraffic();

			List<SyncData> fetches = new List<SyncData>();
			for (int i = 0; i < 10; i++)
			{
				fetches.Add(new SyncData { Id = property.Id, EntityId = 0, SyncType = SyncType.Fetch });
			}

			byte[] packet = StubSerializer.Serialize(new Command {
				IsProperty = true,
				Properties = fetches,
				Timestamp = DateTime.UtcNow.Ticks,
			});

			Receive(packet, senderId: ClientId, fromServer: false);
			Receive(packet, senderId: ClientId + 1, fromServer: false);
			Game.NextFrame();

			Assert.Equal(2, fetchCallbacks);
			Assert.Equal(2, Game.Sent.Count);
		}

		[Fact]
		public void ServerRelay_OfClientBothPropertyUpdate_ShouldExcludeOriginatingClient()
		{
			GivenServer(hostSteamId: HostId);
			Game.Players.Add(ClientId, Vector3D.Zero);
			Game.Players.Add(201, Vector3D.Zero);
			MyEntity entity = Game.CreateEntity();
			NetSync<int> property = new NetSync<int>(entity, TransferType.Both, 0, syncOnLoad: false, limitToSyncDistance: true);
			Game.ClearTraffic();

			Receive(EncodePropertyPacket(property.Id, entity.EntityId, SyncType.Broadcast, 42, from: ClientId), senderId: ClientId, fromServer: false);

			SentPacket relayed = Assert.Single(Game.Sent);
			Assert.Equal(201UL, relayed.Recipient);
			Assert.Equal(HostId, DecodeCommand(relayed).SteamId);
		}

		[Fact]
		public void ServerNonPositionalNetSyncSend_ShouldStampNonZeroTimestamp()
		{
			GivenServer();
			NetSync<int> property = new NetSync<int>(new TestSessionComponent(), TransferType.ServerToClient, 0, syncOnLoad: false);
			Game.ClearTraffic();

			property.Value = 7;

			Command sent = TheOnlyCommandSent();
			Assert.True(sent.Timestamp > 0, $"Expected a non-zero timestamp on server session property send, got {sent.Timestamp}.");
		}

		[Fact]
		public void ServerRelay_OfBothProperty_ShouldRunAfterValueChangedByNetworkValidation()
		{
			GivenServer();
			NetSync<int> property = new NetSync<int>(new TestSessionComponent(), TransferType.Both, 10, syncOnLoad: false);
			property.ValueChangedByNetwork += (oldVal, newVal, sender) =>
			{
				// Server rejects unauthorized client edit locally.
				property.SetValue(oldVal, SyncType.None);
			};
			Game.ClearTraffic();

			Receive(EncodePropertyPacket(property.Id, 0, SyncType.Broadcast, 999, from: ClientId), senderId: ClientId, fromServer: false);

			Assert.Equal(10, property.Value);
			Assert.Empty(Game.Sent);
		}

		[Fact]
		public void ServerRelay_OfBothProperty_ReSerializesAndBroadcastsClampedValue()
		{
			GivenServer();
			Game.Players.Add(ClientId, Vector3D.Zero);
			Game.Players.Add(201, Vector3D.Zero);
			NetSync<int> property = new NetSync<int>(new TestSessionComponent(), TransferType.Both, 10, syncOnLoad: false);
			property.ValueChangedByNetwork += (oldVal, newVal, sender) =>
			{
				if (newVal > 100)
				{
					property.SetValue(100, SyncType.None);
				}
			};
			Game.ClearTraffic();

			Receive(EncodePropertyPacket(property.Id, 0, SyncType.Broadcast, 999, from: ClientId), senderId: ClientId, fromServer: false);

			Assert.Equal(100, property.Value);
			SentPacket relayed = Assert.Single(Game.Sent);
			Assert.Equal(PacketTarget.Others, relayed.Target);
			Assert.Equal(100, StubSerializer.Deserialize<int>(DecodeSyncData(relayed).Data));
		}

		[Fact]
		public void ClosedEntity_ShouldNotFlushQueuedCoalescedUpdate()
		{
			GivenServer();
			Game.Players.Add(ClientId, Vector3D.Zero);
			MyEntity entity = Game.CreateEntity();
			NetSync<int> property = new NetSync<int>(entity, TransferType.ServerToClient, 0, syncOnLoad: false).Coalesce();
			Game.ClearTraffic();

			property.Value = 5;
			entity.Close();
			Game.NextFrame();

			Assert.Empty(Game.Sent);
		}

		[Fact]
		public void ClosedEntity_ShouldNotFlushQueuedFetchOrFetchAnswer()
		{
			GivenServer();
			MyEntity entity = Game.CreateEntity();
			NetSync<int> property = new NetSync<int>(entity, TransferType.ServerToClient, 42, syncOnLoad: false);
			bool callbackInvoked = false;
			property.BeforeFetchRequestResponse += _ => callbackInvoked = true;
			Game.ClearTraffic();

			Receive(EncodePropertyPacket(property.Id, entity.EntityId, SyncType.Fetch, from: ClientId), senderId: ClientId, fromServer: false);
			entity.Close();
			Game.NextFrame();

			Assert.False(callbackInvoked);
			Assert.Empty(Game.Sent);
		}

		[Fact]
		public void EntityProperty_AddedAfterEntityEnteredScene_ShouldStillSyncOnLoad()
		{
			GivenClient();
			MyEntity entity = Game.CreateEntity();
			new NetSync<int>(entity, TransferType.ServerToClient, 0, syncOnLoad: true);
			entity.AddToScene();
			Game.NextFrame();
			Game.ClearTraffic();

			// A second property attached after the entity is already in the scene.
			new NetSync<int>(entity, TransferType.ServerToClient, 0, syncOnLoad: true);
			Game.NextFrame();

			Assert.Single(Game.Sent);
		}

		[Fact]
		public void Descriptor_OnBlockWithNullCubeGrid_ShouldNotThrowWhenLoggingTraffic()
		{
			GivenClient();
			NetworkAPI.LogNetworkTraffic = true;
			MyCubeBlock block = new MyCubeBlock { CubeGrid = null };
			Game.Entities.Add(block);

			Exception thrown = Record.Exception(() => new NetSync<int>(block, TransferType.Both, 0, syncOnLoad: false));

			Assert.Null(thrown);
		}

		[Fact]
		public void ServerDirectedChatMessage_ToRemoteClient_ShouldNotShowOnListenServerHost()
		{
			Server server = GivenServer(hostSteamId: HostId);
			Game.ClearTraffic();

			server.SendCommand(null, "Requires admin rights", steamId: ClientId);

			Assert.Empty(Game.ShownMessages);
		}

		[Fact]
		public void RouteMessage_ConcurrentWithEntityPropertyRegistration_DoesNotThrow()
		{
			GivenClient();
			MyEntity target = Game.CreateEntity();
			NetSync<int> targetProp = new NetSync<int>(target, TransferType.ServerToClient, 0, syncOnLoad: false);
			byte[] data = StubSerializer.Serialize(42);
			Exception backgroundError = null;
			bool stop = false;

			var writer = new System.Threading.Thread(() =>
			{
				try
				{
					for (int i = 0; i < 200 && !stop; i++)
					{
						MyEntity e = new MyEntity();
						new NetSync<int>(e, TransferType.ServerToClient, i, syncOnLoad: false);
						e.Close();
					}
				}
				catch (Exception ex)
				{
					backgroundError = ex;
				}
			});

			writer.Start();
			for (int i = 0; i < 200; i++)
			{
				NetSync.RouteMessage(new SyncData { Id = targetProp.Id, EntityId = target.EntityId, SyncType = SyncType.Post, Data = data }, HostId, 1);
			}
			stop = true;
			writer.Join();

			Assert.Null(backgroundError);
			Assert.Equal(42, targetProp.Value);
		}

		[Fact]
		public void ServerRadiusSend_SkipsBotAndZeroSteamIdPlayers()
		{
			Server server = GivenServer(hostSteamId: HostId);
			((FakePlayer)Game.Session.Player).Position = new Vector3D(1e9, 0, 0);
			FakePlayer bot = Game.Players.Add(999, Vector3D.Zero);
			bot.IsBot = true;
			Game.Players.Add(0, Vector3D.Zero);
			Game.Players.Add(ClientId, Vector3D.Zero);
			Game.ClearTraffic();

			server.SendCommand("ping", Vector3D.Zero, 1000);

			SentPacket sent = Assert.Single(Game.Sent);
			Assert.Equal(ClientId, sent.Recipient);
		}

		[Fact]
		public void NetworkAPIInit_ConcurrentCalls_CreateSingleInstance()
		{
			Game = FakeGame.StartClient();
			NetworkAPI[] seen = new NetworkAPI[4];
			var start = new System.Threading.ManualResetEventSlim(false);
			var threads = new System.Threading.Thread[seen.Length];
			for (int i = 0; i < seen.Length; i++)
			{
				int index = i;
				threads[i] = new System.Threading.Thread(() =>
				{
					start.Wait();
					NetworkAPI.Init(ComId, ModName, "/test");
					seen[index] = NetworkAPI.Instance;
				});
				threads[i].Start();
			}

			start.Set();
			for (int i = 0; i < threads.Length; i++) threads[i].Join();

			Assert.NotNull(NetworkAPI.Instance);
			Assert.All(seen, inst => Assert.Same(NetworkAPI.Instance, inst));
			Assert.Equal(1, Game.Multiplayer.HandlerCount(ComId));
		}
	}
}
