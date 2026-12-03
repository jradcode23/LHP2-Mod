using System.Collections.Concurrent;
using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Enums;
using Archipelago.MultiClient.Net.Helpers;
using Archipelago.MultiClient.Net.MessageLog.Messages;
using Archipelago.MultiClient.Net.Packets;
using System.Diagnostics.CodeAnalysis;
using Archipelago.MultiClient.Net.Models;
using LHP2_Archi_Mod.Configuration;
using Newtonsoft.Json.Linq;
using Archipelago.MultiClient.Net.Converters;

namespace LHP2_Archi_Mod;

// Thank you Sonic Heros AP Devs for being the implementation example

public class ArchipelagoHandler
{
    private const string GAME_NAME = "Lego Harry Potter 5-7";
    private ArchipelagoSession? _session;
    public ArchipelagoSession Session => _session ?? throw new InvalidOperationException("Session has not been initialized.");
    private LoginSuccessful? _loginSuccessful;
    public SlotData? SlotDataInstance;
    public static DateTime LastDeathLinkPacketTime = DateTime.UtcNow;
    public static DateTime LastKnockbackLinkPacketTime = DateTime.UtcNow;
    private string Server { get; set; }
    private int Port { get; set; }
    private string Slot { get; set; }
    private string? Seed { get; set; }
    private string Password { get; set; }
    public Dictionary<long, ScoutedItemInfo>? ScoutedLocations { get; private set; }

    public static bool IsConnected;
    public static bool IsConnecting;
    public const int gameOffset = 400000;
    public static bool IsHooked;

    private Thread? _locationsThread;
    private Thread? _hintThread;
    private Thread? _queuedItemsThread;

    public ArchipelagoHandler(string server, int port, string slot, string password)
    {
        Server = server;
        Port = port;
        Slot = slot;
        Password = password;
        CreateSession();
    }

    [MemberNotNull(nameof(_session))]
    private void CreateSession()
    {
        _session = ArchipelagoSessionFactory.CreateSession(Server, Port);
        _session.MessageLog.OnMessageReceived += OnMessageReceived;
        _session.Socket.SocketClosed += OnSocketClosed;
        _session.Socket.ErrorReceived += OnSessionErrorReceived;
        _session.Socket.PacketReceived += PacketReceived;
        _session.Items.ItemReceived += ItemReceived;
    }

    public void InitConnect()
    {
        IsConnecting = true;
        CreateSession();
        IsConnected = Connect();
        IsConnecting = false;
    }

    // Tells the game what we want done when the connection is closed
    private void OnSocketClosed(string reason = "")
    {
        Game.PrintToLog($"Connection closed ({reason}) Attempting reconnect...");
        Game.PrintToLog("Socket Closed");
        Disconnect();
    }

    // Tells the game what we want done when there is a session error
    private void OnSessionErrorReceived(Exception e, string message)
    {
        Game.PrintToLog($"Connection error ({message}).");
        Game.PrintToLog($"Session Error: {e.GetBaseException().Message}");
        Disconnect();
    }


    // Something went wrong or we need to properly disconnect from the server. Cleanup and re null our session
    public void Disconnect()
    {
        Game.PrintToLog("Disconnected from server and attempting to reconnect. If you close the application, checks will not be sent.");
        _ = _session?.Socket.DisconnectAsync();
        _session = null;
        IsConnected = false;
    }

    // Attempts to connect to the server
    private bool Connect()
    {
        LoginResult result;

        try
        {
            // Check to see if Game/Menu is loaded before trying to connect, we do this to mitigate impact of null values and the game changing things later.
            Game.IsGameLoaded();
            HintSystem.UpdateConnectionStatusText("Connecting. Please wait");
            Seed = Session.ConnectAsync()?.Result?.SeedName;
            Game.PrintToLog(Seed + Slot);

            string deathLink = Mod.Configuration?.ArchipelagoOptions.DeathLink == Config.DeathLinkTag.On ? "DeathLink" : string.Empty;
            string knockbackLink = Mod.Configuration?.ArchipelagoOptions.KnockbackLink == Config.KnockbackLinkTag.On ? "KnockbackLink" : string.Empty;

            string[] tags = new[] { deathLink, knockbackLink }
                .Where(tag => !string.IsNullOrEmpty(tag))
                .ToArray();

            result = Session.LoginAsync(
                game: GAME_NAME,
                name: Slot,
                itemsHandlingFlags: ItemsHandlingFlags.AllItems,
                version: new Version(1, 1, 0),
                tags: tags,
                password: Password
            ).Result;
        }
        catch (Exception e)
        {
            result = new LoginFailure(e.GetBaseException().Message);
            HintSystem.UpdateConnectionStatusText("Failed To Connect");
        }

        if (result.Successful)
        {
            _loginSuccessful = (LoginSuccessful)result;
            // Sets up slot Data
            SlotDataInstance = new(_loginSuccessful.SlotData);
            SlotDataInstance.PrintData();
            var locationIDs = BuildLocationIds();
            var scouting = Session.Locations.ScoutLocationsAsync(HintCreationPolicy.None, locationIDs);
            HintSystem.UpdateConnectionStatusText("Hooking, Please Wait");
            IsHooked = Mod.InitOnMenu();
            // Store our slot name in game to access later
            Mod.GameInstance!.PlayerName = Slot;
            // Tell DataStorage we are on the menu
            Session.DataStorage[Scope.Slot, "map"].Initialize(402);
            // Initialize the death Count. Does not overwrite an existing value if player is reconnecting
            Session.DataStorage[Scope.Slot, "deathCount"].Initialize(0);
            UpdateNewGameText();
            CharacterHandler.ReleaseDLCPurchasesOnLegacy();
            EnsureBackgroundThreads();
            scouting.Wait();
            ScoutedLocations = scouting.Result;
            //resync here
            return true;
        }
        var failure = (LoginFailure)result;
        var errorMessage = $"Failed to Connect to {Server}:{Port} as {Slot}";
        errorMessage = failure.Errors.Aggregate(errorMessage, (current, error) => current + $"\n    {error}");
        errorMessage = failure.ErrorCodes.Aggregate(errorMessage, (current, error) => current + $"\n    {error}");
        Game.PrintToLog(errorMessage);
        Game.PrintToLog($"Attempting reconnect...");
        return false;
    }

    // This is a helper function that compares the APWorld and Mod Versions. If they don't agree, they will print the versions over the New Game Text
    public static void UpdateNewGameText()
    {
        int APWorld = Mod.LHP2_Archipelago!.SlotDataInstance!.APWorldVersion;
        bool isHooked = IsHooked;
        bool versionAgree = Mod.ModVersion == APWorld;
        if (isHooked && versionAgree)
        {
            HintSystem.UpdateConnectionStatusText("Ready to Play");
        }
        else if (!isHooked)
        {
            HintSystem.UpdateConnectionStatusText("Failed To Hook");
        }
        else if (!versionAgree)
        {
            HintSystem.UpdateConnectionStatusText($"Version Mismatch: AP: {APWorld}, Mod:{Mod.ModVersion}");
            Game.PrintToLog($"APWorld Version: {APWorld}, Mod Version: {Mod.ModVersion}");
        }
    }

    // Function to build an array of all location IDs in the game for scouting purposes. 
    private static long[] BuildLocationIds()
    {
        var ids = new List<long>();
        ids.AddRange(Enumerable.Range(gameOffset, Game.MaxItemID).Select(i => (long)i));
        return [.. ids];
    }

    public void CreateHint(int player, long[] hintLocationID)
    {
        Session.Hints.CreateHints(player, locationIds: hintLocationID);
    }

    /* Tells archi want we want to do when an item is received. 
    Majority of items besides the groupings in this function are given to the player when they sync up with the item/location container. 
    However, there are a few we want the player to have instantaneously so we handle those instances here.
    */
    private void ItemReceived(ReceivedItemsHelper helper)
    {
        while (helper.Any())
        {
            var item = helper.DequeueItem();
            int itemID = (int)item.ItemId - gameOffset;
            bool prevInShop = false, prevInLevelSelect = false;

            // Verify if the player is in a shop or in the level selector since we give them certain items instantly if they are
            if (Mod.GameInstance != null)
            {
                lock (Mod.GameInstance.StateLock)
                {
                    prevInShop = Mod.GameInstance.PrevInShop;
                    prevInLevelSelect = Mod.GameInstance.PrevInLevelSelect;
                }
            }

            if (Mod.GameInstance != null && prevInShop && (itemID < 750 || itemID > 753) && (itemID < 800 || itemID > 803))
            {
                // Token or red brick purchasable
                if ((itemID >= 900 && itemID <= 935) || (itemID >= 213 && itemID <= 425))
                {
                    Game.ManageItem(itemID);
                }
                return;
            }
            // If in level select, we give them any item but purple stud
            if (Mod.GameInstance != null && prevInLevelSelect && (itemID < 750 || itemID > 753) && (itemID < 800 || itemID > 803))
            {
                Game.ManageItem(itemID);
                return;
            }
            // If the player is controllable, we give them purple studs, any spells/abilities, and Horcruxes
            if (Mod.GameInstance != null && Game.IsPlayerControllable() && Mod.GameInstance!.Player1 != null)
            {
                // Handle Spells/Abilities
                if (itemID >= Game.SpellPurchOffset)
                {
                    Game.ManageItem(itemID);
                    int mapID;
                    lock (Mod.GameInstance!.MapLock)
                    {
                        mapID = Mod.GameInstance!.MapID;
                    }
                    SpellHandler.SpellMapLogic(mapID);
                    return;
                }
                // Handle Purple Studs
                if (itemID >= 750 && itemID <= 753)
                {
                    HubHandler.HandleSaveFileItems(itemID, false);
                    return;
                }
                // Handle Trap
                if (itemID >= 800 && itemID <= 803)
                {
                    HubHandler.HandleSaveFileItems(itemID, true);
                    return;
                }
            }
            // Handle Purple Stud or Trap if player isn't controllable (could be in the menu or loading screen)
            if ((!Game.IsPlayerControllable() || Mod.GameInstance!.Player1 == null) && ((itemID >= 750 && itemID <= 753) || (itemID >= 800 && itemID <= 803)))
            {
                EnqueueItem(itemID);
                return;
            }
        }
    }

    public void EnqueueItem(int itemID)
    {
        _queuedItems.Enqueue(itemID);
    }

    // Once Goal is completed, this function is called
    public void Release()
    {
        Session.SetGoalAchieved();
    }

    // This is the function we use to send completed locations. Pass the ID to this function and it will be marked complete.
    public void CheckLocation(Int64 id)
    {
        _locationsToCheck.Enqueue(id + gameOffset);
    }

    private ConcurrentQueue<Int64> _locationsToCheck = new();
    private ConcurrentQueue<Int64> _queuedItems = new();
    private readonly object _locationsLock = new();
    private readonly object _itemsLock = new();

    // This functions is a separate thread that will tell the server that our player has complete their location checks. Done in a separate thread to keep the game running and not relying on the server.
    public void RunCheckLocationsFromList()
    {
        while (true)
        {
            if (_locationsToCheck.TryPeek(out _))
            {
                if (IsConnected && _session != null)
                {
                    if (_locationsToCheck.TryDequeue(out long locationId))
                    {
                        Session.Locations.CompleteLocationChecks(locationId);
                    }
                }
                else
                {
                    Thread.Sleep(100);
                }
            }
            else
            {
                Thread.Sleep(100);
            }
        }
    }

    private void EnsureBackgroundThreads()
    {
        if (_locationsThread == null || !_locationsThread.IsAlive)
        {
            _locationsThread = new Thread(RunCheckLocationsFromList)
            {
                IsBackground = true
            };
            _locationsThread.Start();
        }

        if (_hintThread == null || !_hintThread.IsAlive)
        {
            _hintThread = new Thread(HintSystem.HandleMessages)
            {
                IsBackground = true
            };
            _hintThread.Start();
        }

        if (_queuedItemsThread == null || !_queuedItemsThread.IsAlive)
        {
            _queuedItemsThread = new Thread(HandleQueuedItems)
            {
                IsBackground = true
            };
            _queuedItemsThread.Start();
        }
    }

    // If there are instantenous items (like purple studs and traps) that we queue up because the player wasn't controllable, this is a separate thread that waits until the player is controllable to pass them the item. 
    public void HandleQueuedItems()
    {
        while (true)
        {
            if (_queuedItems.TryPeek(out var itemId))
            {
                if (Game.IsPlayerControllable() && Mod.GameInstance!.Player1 != null)
                {
                    if (_queuedItems.TryDequeue(out itemId))
                    {
                        // Console.WriteLine($"Handling queued item with game ID {itemId}");
                        if (itemId >= 750 && itemId <= 753)
                        {
                            HubHandler.HandleSaveFileItems((int)itemId, false);
                            continue;
                        }
                        if (itemId >= 800 && itemId <= 803)
                        {
                            HubHandler.HandleSaveFileItems((int)itemId, true);
                        }
                    }
                }
                else
                {
                    Thread.Sleep(100);
                }
            }
            else
            {
                Thread.Sleep(100);
            }
        }
    }

    // Helper function to verify if a location has already been completed (includes if it was collected by server)
    public bool IsLocationChecked(Int64 id)
    {
        lock (_locationsLock)
        {
            return Session.Locations.AllLocationsChecked.Contains(id + gameOffset);
        }
    }

    /*
    This archi is designed to sync the game state to either the items received state, the locations completed state, or a mixture of both.
    These following functions take the range of archi IDs as parameters and will update the game state to match whether the item has been received or the location checked.
    */

    // Updates Game state to Items
    public void UpdateBasedOnItems(Int64 minItemId, Int64 maxItemId)
    {
        lock (_itemsLock)
        {
            foreach (var item in Session.Items.AllItemsReceived)
            {
                // Only process items whose AP item ID falls within the desired range
                if (item.ItemId - gameOffset < minItemId || item.ItemId - gameOffset > maxItemId)
                    continue;

                var gameId = item.ItemId - gameOffset;
                Game.ManageItem((int)gameId);
            }
        }
    }

    // Updates Game state to locations
    public void UpdateBasedOnLocations(Int64 minLocationId, Int64 maxLocationId)
    {
        lock (_locationsLock)
        {
            foreach (var location in Session.Locations.AllLocationsChecked)
            {
                // Only handle locations within the desired ID range
                if (location - gameOffset < minLocationId || location - gameOffset > maxLocationId)
                    continue;

                var gameId = location - gameOffset;
                Game.ManageItem((int)gameId);
            }
        }
    }

    // Helper Function to count how many items inbetween a certain archi ID range have been received
    public int CountItemsCheckedInRange(Int64 start, Int64 end)
    {
        lock (_itemsLock)
        {
            var startId = start + gameOffset;
            var endId = end + gameOffset;
            return Session.Items.AllItemsReceived.Count(item => item.ItemId >= startId && item.ItemId <= endId);
        }
    }

    // Helper Function to count how many items inbetween a certain archi ID range have been received
    public int CountLocationsCheckedInRange(Int64 start, Int64 end)
    {
        lock (_locationsLock)
        {
            var startId = start + gameOffset;
            var endId = end + gameOffset;
            // Count checks not sent yet: the win check runs right after a level is reported
            return Session.Locations.AllLocationsChecked.Concat(_locationsToCheck).Distinct()
                .Count(location => location >= startId && location <= endId);
        }
    }

    // Helper Function to count how many items with a specific archi ID (i.e. gold brick or purple stud) have been received
    public int CountItemsReceivedWithId(Int64 gameId)
    {
        lock (_itemsLock)
        {
            var targetId = gameId + gameOffset;
            return Session.Items.AllItemsReceived.Count(item => item.ItemId == targetId);
        }
    }

    // Helper Function to handle Messages received from the server
    private static void OnMessageReceived(LogMessage message)
    {
        byte itemFlag;
        switch (message)
        {
            // Implementation for when hint messages are received from the server
            case HintItemSendLogMessage hintMessage:
                // Currently printing all hint messages in case it breaks something
                Game.PrintToLog($"Hint Message Received: {hintMessage.ToString() ?? string.Empty}");
                itemFlag = GetItemFlag(hintMessage.Item);
                string hntmsg = hintMessage.ToString() ?? string.Empty;

                if (!hintMessage.IsRelatedToActivePlayer)
                {
                    Game.PrintToLog("Hint not related to active player, skipping");
                    return;
                }

                HintSystem.EnqueueMessage(hntmsg, itemFlag);
                break;
            case ItemSendLogMessage itemMessage:
                // Currently printing all Item messages in case it breaks something
                Game.PrintToLog($"Item Message Received: {itemMessage.ToString() ?? string.Empty}");
                itemFlag = GetItemFlag(itemMessage.Item);
                string itmmsg = itemMessage.ToString() ?? string.Empty;

                if (!itemMessage.IsRelatedToActivePlayer)
                {
                    Game.PrintToLog($"Item not related to active player, skipping");
                    return;
                }

                HintSystem.EnqueueMessage(itmmsg, itemFlag);
                break;
            case GoalLogMessage goalLogMessage:
                HintSystem.EnqueueMessage(goalLogMessage.ToString(), 3);
                break;
            default:
                /* 
                Printing all messages in case it breaks something, but don't think that will be the case.
                Prints the message type too in case there is something we want to print in the future
                */
                Game.PrintToLog($"{message.GetType().Name} Received: {message.ToString() ?? string.Empty}");
                bool isCheatMessage = message.ToString() != null && message.ToString().Contains("Cheat console");
                if (isCheatMessage)
                {
                    HintSystem.EnqueueMessage(message.ToString(), 3); // If we get a cheat console message, we want to print it
                }
                break;
        }
    }

    // Helper function to help determine what type of item (progression/Trap/Filler) was sent/received. Used to determine the in game text color.
    private static byte GetItemFlag(ItemInfo item)
    {
        Game.PrintToLog($"Item flags are: {item.Flags}");
        if ((item.Flags & ItemFlags.Trap) == ItemFlags.Trap)
        {
            return 0; // 0 is Red
        }
        if ((item.Flags & ItemFlags.Advancement) == ItemFlags.Advancement)
        {
            return 3; // 3 is Purple
        }
        if ((item.Flags & ItemFlags.NeverExclude) == ItemFlags.NeverExclude)
        {
            // The Collection's palette has no index 6 (shows black)
            return (byte)(Addresses.GameVersion.Is64 ? 1 : 6); // 6 is Dark Blue
        }
        if ((item.Flags & ItemFlags.None) == ItemFlags.None)
        {
            return 2; // 2 is Light Blue
        }
        return 5; // Default flag which is gray
    }

    // This function is used to update the value in Data Storage
    // It is currently used for map auto tracking and keeping track of deaths sent
    public void UpdateDataStorage(string type, int value)
    {
        Session.DataStorage[Scope.Slot, type] = value;
    }

    // This helper function is to read teh value of a variable in Data Storage
    // This is currently used to keep track of deaths
    public int GetDataStorageValue(string type)
    {
        return Session.DataStorage[Scope.Slot, type];
    }

    private double LastReceivedDeath = 0;
    private string LastReceivedDeathSource = string.Empty;
    private double LastReceivedKnockback = 0;
    private string LastReceivedKnockSource = string.Empty;
    public bool SendDeath()
    {
        if (!IsConnected || _session == null)
        {
            Game.PrintToLog("Not connected to Archipelago server. Cannot send DeathLink packet.");
            return false;
        }

        BouncePacket packet = new();
        // The packet time is a UTC Unix timestamp: local time would be off by the time zone
        var now = DateTime.UtcNow;

        if (now - LastDeathLinkPacketTime < TimeSpan.FromSeconds(1))
            return true; // Prevent sending too many packets in a short time

        packet.Tags = ["DeathLink"];
        packet.Data = new Dictionary<string, JToken>
        {
            { "time", now.ToUnixTimeStamp() },
            { "source", Slot },
            { "cause", $"{Mod.GameInstance!.PlayerName} didn't cast Expelliarmus fast enough" }
        };

        if (packet.Data.TryGetValue("source", out var sourceObj))
        {
            var source = sourceObj?.ToString() ?? "Unknown";

            if (packet.Data.TryGetValue("time", out var timeObj))
            {
                var time = timeObj?.ToString() ?? "Unknown";
                Game.PrintToLog(
                    $"Sending DeathLink Packet: {source}:: with time: {time}");
            }

        }
        _session.Socket.SendPacket(packet);
        LastDeathLinkPacketTime = now;
        return true;
    }

    public bool SendKnockBack()
    {
        if (!IsConnected || _session == null)
        {
            Game.PrintToLog("Not connected to Archipelago server. Cannot send KnockbackLink packet.");
            return false;
        }


        BouncePacket packet = new();
        // The packet time is a UTC Unix timestamp: local time would be off by the time zone
        var now = DateTime.UtcNow;

        if (now - LastKnockbackLinkPacketTime < TimeSpan.FromSeconds(1))
            return true; // Prevent sending too many packets in a short time

        packet.Tags = ["KnockbackLink"];
        packet.Data = new Dictionary<string, JToken>
        {
            { "time", now.ToUnixTimeStamp() },
            { "source", Slot },
            { "cause", $"{Mod.GameInstance!.PlayerName} was hit by a curse." },
            { "value", new JObject
                {
                    ["x"] = 0.0,
                    ["y"] = 1.0,
                    ["z"] = 0.0
                }
            },
        };

        if (packet.Data.TryGetValue("source", out var sourceObj))
        {
            var source = sourceObj?.ToString() ?? "Unknown";

            if (packet.Data.TryGetValue("time", out var timeObj))
            {
                var time = timeObj?.ToString() ?? "Unknown";
                Game.PrintToLog(
                                $"Sending KnockbackLink Packet: {source}:: with time: {time}");
            }

        }
        _session.Socket.SendPacket(packet);
        LastKnockbackLinkPacketTime = now;
        return true;
    }

    private void PacketReceived(ArchipelagoPacketBase packet)
    {
        switch (packet)
        {
            case BouncePacket bouncePacket:
                BouncePacketReceived(bouncePacket);
                break;
        }
    }

    private void BouncePacketReceived(BouncePacket packet)
    {
        // Game.PrintToLog($"Bounce Packet Received. Configuration Death Link: {Mod.Configuration?.ArchipelagoOptions.DeathLink}. Packet Tags: {string.Join(", ", packet.Tags)}");
        if (Mod.Configuration?.ArchipelagoOptions.DeathLink == Config.DeathLinkTag.On)
            ProcessBouncePacket(packet, "DeathLink", ref LastReceivedDeath, ref LastReceivedDeathSource, (source, data) =>
            {
                var cause = data.TryGetValue("cause", out var causeObj)
                    ? causeObj?.ToString() ?? $"Death Received from {source}"
                    : $"Death Received from {source}";

                Mod.GameInstance!.Player1?.ReceiveDeathLink(cause);
            });
        if (Mod.Configuration?.ArchipelagoOptions.KnockbackLink == Config.KnockbackLinkTag.On)
            ProcessBouncePacket(packet, "KnockbackLink", ref LastReceivedKnockback, ref LastReceivedKnockSource, (source, data) =>
            {
                var cause = data.TryGetValue("cause", out var causeObj)
                ? causeObj?.ToString() ?? $"Knockback Received from {source}"
                : $"Knockback Received from {source}";
                Mod.GameInstance!.Player1?.ReceiveKnockbackLink(cause);
            });
    }

    private static void ProcessBouncePacket(BouncePacket packet, string tag, ref double lastTime, ref string lastSource, Action<string, Dictionary<string, JToken>> handler)
    {
        if (!packet.Tags.Contains(tag))
            return;
        if (!packet.Data.TryGetValue("source", out var sourceObj))
            return;
        var source = sourceObj?.ToString() ?? "Unknown";
        if (source == Mod.GameInstance?.PlayerName)
            return; // Ignore packets sent by ourselves
        if (!packet.Data.TryGetValue("time", out var timeObj) || timeObj is null)
            return;

        if (timeObj.Type != JTokenType.Integer && timeObj.Type != JTokenType.Float)
            return;

        var currentUnixTime = timeObj.Value<double>();
        var roundedUnixTime = Math.Round(currentUnixTime, MidpointRounding.AwayFromZero);

        if (lastTime != 0f && source == lastSource && Math.Abs(currentUnixTime - lastTime) <= 1.0)
        {
            Game.PrintToLog($"Last Time: {lastTime}, Last Source: {lastSource}, Current Time: {roundedUnixTime}, Current source: {source}");
            return;
        }

        lastTime = roundedUnixTime;
        lastSource = source;

        if (packet.Data.TryGetValue("cause", out var causeObj))
        {
            var cause = causeObj?.ToString() ?? "Unknown";
            Game.PrintToLog($"Received Bounce Packet with Tag: {tag} :: {cause}");
        }
        handler(source, packet.Data);
    }

    public void UpdateTags(string[] tags)
    {
        if (!IsConnected || _session == null)
        {
            Game.PrintToLog("Not connected to Archipelago server. Cannot update tags.");
            return;
        }
        var packet = new ConnectUpdatePacket
        {
            Tags = tags,
            ItemsHandling = ItemsHandlingFlags.AllItems
        };
        _session.Socket.SendPacket(packet);
    }
}