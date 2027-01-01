using System.Collections.Concurrent;
using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Enums;
using Archipelago.MultiClient.Net.Helpers;
using Archipelago.MultiClient.Net.MessageLog.Messages;
using Archipelago.MultiClient.Net.Packets;
using Archipelago.MultiClient.Net.Models;
using LHP2_Archi_Mod.Configuration;
using Newtonsoft.Json.Linq;
using Archipelago.MultiClient.Net.Converters;

namespace LHP2_Archi_Mod;

// Thank you Sonic Heros AP Devs for being the implementation example

public class APHandler(string server, int port, string slot, string password)
{
    private const string GAME_NAME = "Lego Harry Potter 5-7";
    private ArchipelagoSession? _session;
    public ArchipelagoSession Session => _session ?? throw new InvalidOperationException("Session has not been initialized.");
    private LoginSuccessful? _loginSuccessful;
    public SlotData? SlotDataInstance;
    private static DateTime LastDeathLinkPacketTime = DateTime.UtcNow;
    private static DateTime LastKnockbackLinkPacketTime = DateTime.UtcNow;
    private string Server { get; set; } = server;
    private int Port { get; set; } = port;
    private string Slot { get; set; } = slot;
    private string? Seed { get; set; }
    private string Password { get; set; } = password;
    public Dictionary<long, ScoutedItemInfo>? ScoutedLocations { get; private set; }

    public bool IsConnected;
    public bool IsConnecting;
    public const int gameOffset = 400000;
    private static bool IsHooked;

    private Thread? _locationsThread;
    private Thread? _hintThread;
    private Thread? _queuedItemsThread;

    // This function creates the session and assigns our functions to the different session helpers 
    private void CreateSession()
    {
        _session = ArchipelagoSessionFactory.CreateSession(Server, Port);
        _session.MessageLog.OnMessageReceived += OnMessageReceived;
        _session.Socket.SocketClosed += OnSocketClosed;
        _session.Socket.ErrorReceived += OnSessionErrorReceived;
        _session.Socket.PacketReceived += PacketReceived;
        _session.Items.ItemReceived += ItemReceived;
    }

    // This function runs adjusts our variables to wether we are connected or not, creates the session, and runs our connect function.
    public void InitConnect()
    {
        IsConnecting = true;
        CreateSession();
        IsConnected = Connect();
        IsConnecting = false;
    }

    // Tells the game what we want done when the connection socket is closed
    private void OnSocketClosed(string reason = "")
    {
        Helper.PrintToLog($"Connection closed ({reason}) Attempting reconnect...");
        Helper.PrintToLog("Socket Closed");
        Disconnect();
    }

    // Tells the game what we want done when there is a session error
    private void OnSessionErrorReceived(Exception e, string message)
    {
        Helper.PrintToLog($"Connection error ({message}).");
        Helper.PrintToLog($"Session Error: {e.GetBaseException().Message}");
        Disconnect();
    }

    // Something went wrong or we need to properly disconnect from the server. Cleanup and re null our session
    public void Disconnect()
    {
        Helper.PrintToLog("Disconnected from server and attempting to reconnect. If you close the application, checks will not be sent.");
        _ = _session?.Socket.DisconnectAsync();
        _session = null;
        _loginSuccessful = null;
        IsConnected = false;
    }

    // Attempts to connect to the server and runs our initial checks once connecting
    private bool Connect()
    {
        LoginResult result;

        try
        {
            // Check to see if Game/Menu is loaded before trying to connect
            // We do this to mitigate impact of null pointers while the game is loading and so the game doesn't change things while loading.
            Game.IsGameLoaded();

            // Overwrite the New Game Text to indicate that it is connecting
            HintSystem.UpdateConnectionStatusText("Connecting. Please wait");
            Seed = Session.ConnectAsync()?.Result?.SeedName;
            Helper.PrintToLog(Seed + Slot);

            // Determine what tags the player is playing with
            string[] tags = CreateTagArray();

            // Attempt to connect
            result = Session.LoginAsync(
                game: GAME_NAME,
                name: Slot,
                itemsHandlingFlags: ItemsHandlingFlags.AllItems,
                version: new Version(1, 2, 0),
                tags: tags,
                password: Password
            ).Result;
        }
        catch (Exception e)
        {
            result = new LoginFailure(e.GetBaseException().Message);
            HintSystem.UpdateConnectionStatusText("Failed To Connect");
        }

        // Run our initial checks if the connection is successful
        if (result.Successful)
        {
            _loginSuccessful = (LoginSuccessful)result;

            // Sets up and prints the slot Data
            SlotDataInstance = new(_loginSuccessful.SlotData);
            SlotDataInstance.PrintData();

            // Initializes the Map ID in Data Storage (402 is main menu).
            // Does not overwrite an existing value if the player is reconnecting.
            InitializeDataStorage("map", 402);
            // Initialize the death Count. Does not overwrite an existing value if player is reconnecting
            InitializeDataStorage("deathCount", 0);
            // Initialize the death link amnesty value in data storage. Does not overwrite an existing value upon reconnection
            int deathLinkAmnesty = SlotDataInstance.DeathLinkAmnesty;
            InitializeDataStorage("deathLinkAmnestySend", deathLinkAmnesty);
            InitializeDataStorage("deathLinkAmnestyReceive", deathLinkAmnesty);

            // We print the item name over the shop purchase. This sends a request to the server to know what is on those locations.
            var scouting = Session.Locations.ScoutLocationsAsync(HintCreationPolicy.None, BuildLocationIds());

            // This runs our hook setup function and overwrites the New Game text to say that
            HintSystem.UpdateConnectionStatusText("Hooking, Please Wait");
            IsHooked = Mod.InitOnMenu();

            // Store our slot name in game to access later
            Mod.GameInstance!.PlayerName = Slot;

            // This function updates the new game text based on if we were able to connect/hook
            UpdateNewGameText();

            // DLC characters don't exist on the standalone edition. This function sends the checks if the player is playing on the standalone edition, but chose the collection edition in the YAML
            CharacterHandler.ReleaseDLCPurchasesOnLegacy();

            // This function ensures that our threads are created and doesn't re-create them on reconnect
            EnsureBackgroundThreads();

            // Store the results of our location scout once hearing back from the server.
            scouting.Wait();
            ScoutedLocations = scouting.Result;

            return true;
        }

        // If we can't connect, print the reason for failure
        var failure = (LoginFailure)result;
        var errorMessage = $"Failed to Connect to {Server}:{Port} as {Slot}";
        errorMessage = failure.Errors.Aggregate(errorMessage, (current, error) => current + $"\n    {error}");
        errorMessage = failure.ErrorCodes.Aggregate(errorMessage, (current, error) => current + $"\n    {error}");
        Helper.PrintToLog(errorMessage);
        Helper.PrintToLog($"Attempting reconnect...");
        return false;
    }

    // This function is used to create the string[] that is communicated to the AP server
    // These tags indicate what links the player is playing with.
    public static string[] CreateTagArray()
    {
        string deathLink = Mod.Configuration?.ArchipelagoOptions.DeathLink == Config.DeathLinkTag.On ? "DeathLink" : string.Empty;
        string knockbackLink = Mod.Configuration?.ArchipelagoOptions.KnockbackLink == Config.KnockbackLinkTag.On ? "KnockbackLink" : string.Empty;

        string[] tags = [.. new[] { deathLink, knockbackLink }.Where(tag => !string.IsNullOrEmpty(tag))];

        return tags;
    }

    // This function Updates the New Game Text to display the final status
    // It compares the APWorld and Mod Versions as well as determines if we hooked properly
    public static void UpdateNewGameText()
    {
        // Read the APWorld version in slot data
        int APWorld = Mod.LHP2_AP!.SlotDataInstance!.APWorldVersion;

        // Read whether hooks are set up.
        bool isHooked = IsHooked;

        // Compare results and print over the new game text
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
            Helper.PrintToLog($"APWorld Version: {APWorld}, Mod Version: {Mod.ModVersion}");
        }
    }

    // Function to build an array of all location IDs in the game for scouting purposes. 
    // Used for printing over shop text.
    private static long[] BuildLocationIds()
    {
        var ids = new List<long>();
        ids.AddRange(Enumerable.Range(gameOffset, Game.MaxItemID + 1).Select(i => (long)i));
        return [.. ids];
    }

    // This function creates a hint on the server.
    // In Horcrux win, we give the player Horcrux hints once they complete certain levels/lessons
    public void CreateHint(int player, long[] hintLocationID)
    {
        Session.Hints.CreateHints(player, locationIds: hintLocationID);
    }

    /* 
    Tells archi want we want to do when an item is received. 
    Majority of items besides the groupings in this function are given to the player when they sync up with the item/location collections. 
    However, there are a few we want the player to have instantaneously so we handle those instances here.
    */
    private void ItemReceived(ReceivedItemsHelper helper)
    {
        while (helper.Any())
        {
            // Get the item and convert it from Server ID to shortened ID (we have a 400000 offset)
            var item = helper.DequeueItem();
            int itemID = (int)item.ItemId - gameOffset;
            bool prevInShop = false, prevInLevelSelect = false, prevInMenu = false;

            if (Mod.GameInstance == null)
            {
                Helper.PrintToLog("Can't Handle Item. Game Instance is null");
                continue;
            }

            // Check whether is the item is a trap or stud
            bool isTrap = IsTrapID(itemID);
            bool isStud = IsStudID(itemID);

            // Verify if the player is in a shop or in the level selector since we give them certain items instantly
            lock (Mod.GameInstance.StateLock)
            {
                prevInShop = Mod.GameInstance.PrevInShop;
                prevInLevelSelect = Mod.GameInstance.PrevInLevelSelect;
                prevInMenu = Mod.GameInstance.PrevInMenu;
            }

            // If the player is in a shop & the item isn't a stud or trap
            if (prevInShop && !isTrap && !isStud)
            {
                // We want them to have a character token or red brick purchasable immediately
                if ((itemID >= 900 && itemID <= 935) || (itemID >= 213 && itemID <= 425))
                {
                    Game.ManageItem(itemID);
                    continue;
                }
            }

            // If in level select, we give them any item but traps & studs
            if (prevInLevelSelect && !isTrap && !isStud)
            {
                Game.ManageItem(itemID);
                continue;
            }

            // If is in menu, we give them any item but traps
            if (prevInMenu && !isTrap)
            {
                Game.ManageItem(itemID);
                continue;
            }

            // If the player is controllable, we give them studs, any spells/abilities, Traps, and Horcruxes
            if (Game.IsPlayerControllable() && Mod.GameInstance!.Players != null)
            {
                // Handle Spells/Abilities
                if (itemID >= Game.SpellPurchOffset)
                {
                    // Give Spell to the player
                    Game.ManageItem(itemID);

                    // Get Map ID
                    int mapID;
                    lock (Mod.GameInstance!.MapLock)
                    {
                        mapID = Mod.GameInstance!.MapID;
                    }

                    // Make sure that we didn't give them a spell that they weren't supposed to have on that map
                    SpellHandler.SpellMapLogic(mapID);
                    continue;
                }

                // Handle Studs
                if (isStud)
                {
                    HubHandler.HandleSaveFileItems(itemID, false);
                    continue;
                }

                // Handle Trap
                if (isTrap)
                {
                    HubHandler.HandleSaveFileItems(itemID, true);
                    continue;
                }
            }

            // Handle Purple Stud or Trap if player isn't controllable (could be in the menu or loading screen)
            if (isTrap || isStud)
            {
                EnqueueInstantItem(itemID);
                continue;
            }
        }
    }

    // Helper function to verify if item ID is a trap
    private static bool IsTrapID(int itemID)
    {
        return itemID >= 800 && itemID <= 803;
    }

    // Helper function to verify if item ID is a stud
    private static bool IsStudID(int itemID)
    {
        return itemID >= 750 && itemID <= 753;
    }

    // Function to mark the player as goaled on the server
    public void Release()
    {
        Session.SetGoalAchieved();
    }

    // Upon connecting, this function verifies if our threads are alive or will create them
    // This is used because server drops can happen and we don't want multiple threads created for a disconnect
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

    // These are our queues for locations to send to the server and instant items we want the player to be controllable to receive.
    private readonly ConcurrentQueue<long> _locationsToCheck = new();
    private readonly ConcurrentQueue<int> _queuedItems = new();

    // This function enqueues locations to be marked completed on the server.
    public void CheckLocation(long locationID)
    {
        _locationsToCheck.Enqueue(locationID + gameOffset);
    }

    // This functions is a separate thread that will tell the server that our player has complete a location. 
    // Done in a separate thread to keep the game running and not relying on the server.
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
            }
            else
            {
                Thread.Sleep(100);
            }
        }
    }

    // Function to enqueue an item we want the player to be controllable when received
    public void EnqueueInstantItem(int itemID)
    {
        _queuedItems.Enqueue(itemID);
    }

    // If there are instantenous items (like studs and traps) that we queue up because the player wasn't controllable
    // This is a separate thread that waits until the player is controllable to give them the item. 
    public void HandleQueuedItems()
    {
        while (true)
        {
            if (_queuedItems.TryPeek(out var itemID))
            {
                if (Game.IsPlayerControllable() && Mod.GameInstance!.Players != null)
                {
                    if (_queuedItems.TryDequeue(out itemID))
                    {
                        if (IsStudID(itemID))
                        {
                            HubHandler.HandleSaveFileItems(itemID, false);
                            continue;
                        }
                        if (IsTrapID(itemID))
                        {
                            HubHandler.HandleSaveFileItems(itemID, true);
                        }
                    }
                }
            }
            Thread.Sleep(100);
        }
    }

    /*
    This archi is designed to sync the game state to either the items received state, the locations completed state, or a mixture of both.
    These following functions take the range of archi IDs as parameters and will update the game state to match whether the item has been received or the location checked.
    */


    // This function checks if a location has already been completed (includes if it was collected by server)
    public bool IsLocationChecked(long locationID)
    {

        return Session.Locations.AllLocationsChecked.Contains(locationID + gameOffset);

    }

    // Updates Game state/flags to match the items received from the server. 
    // The parameters are the range of Archi IDs that you want to update
    public void UpdateBasedOnItems(long minItemId, long maxItemId)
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

    // Updates Game state/flags to match the locations sent to the server. 
    // The parameters are the range of Archi IDs that you want to update
    public void UpdateBasedOnLocations(long minLocationId, long maxLocationId)
    {

        foreach (var location in Session.Locations.AllLocationsChecked)
        {
            // Only process items whose AP item ID falls within the desired range
            if (location - gameOffset < minLocationId || location - gameOffset > maxLocationId)
                continue;

            var gameId = location - gameOffset;
            Game.ManageItem((int)gameId);
        }

    }

    // This function counts how many items between a certain archi ID range have been received from the server
    public int CountItemsCheckedInRange(long start, long end)
    {
        var startId = start + gameOffset;
        var endId = end + gameOffset;
        return Session.Items.AllItemsReceived.Count(item => item.ItemId >= startId && item.ItemId <= endId);
    }

    // This function counts how many locations inbetween a certain archi ID range have been completed on the server
    public int CountLocationsCheckedInRange(long start, long end)
    {
        var startId = start + gameOffset;
        var endId = end + gameOffset;
        // Uses Distinct so that send_location doesn't make someone goal early
        return Session.Locations.AllLocationsChecked.Concat(_locationsToCheck).Distinct()
            .Count(location => location >= startId && location <= endId);
    }

    // This function counts how many items with a specific archi ID (i.e. gold brick, trap, or stud) have been received
    public int CountItemsReceivedWithId(long gameId)
    {
        var targetId = gameId + gameOffset;
        return Session.Items.AllItemsReceived.Count(item => item.ItemId == targetId);

    }

    // This function is passed to an AP helper and tells it what we want done when we receive a message from the server
    private static void OnMessageReceived(LogMessage message)
    {
        byte itemFlag;
        switch (message)
        {
            // Implementation for when hint messages are received from the server
            case HintItemSendLogMessage hintMessage:
                // // Currently printing all hint messages in case it breaks something
                // Helper.PrintToLog($"Hint Message Received: {hintMessage.ToString() ?? string.Empty}");
                itemFlag = GetItemFlag(hintMessage.Item);
                string hntmsg = hintMessage.ToString() ?? string.Empty;

                if (!hintMessage.IsRelatedToActivePlayer)
                {
                    // Helper.PrintToLog("Hint not related to active player, skipping");
                    return;
                }

                HintSystem.EnqueueMessage(hntmsg, itemFlag);
                break;
            case ItemSendLogMessage itemMessage:
                // // Currently printing all Item messages in case it breaks something
                // Helper.PrintToLog($"Item Message Received: {itemMessage.ToString() ?? string.Empty}");
                itemFlag = GetItemFlag(itemMessage.Item);
                string itmmsg = itemMessage.ToString() ?? string.Empty;

                if (!itemMessage.IsRelatedToActivePlayer)
                {
                    // Helper.PrintToLog($"Item not related to active player, skipping");
                    return;
                }

                HintSystem.EnqueueMessage(itmmsg, itemFlag);
                break;
            case GoalLogMessage goalLogMessage:
                HintSystem.EnqueueMessage(goalLogMessage.ToString(), 3);
                break;
            default:
                // Cheat Console messages come across as just normal messsages. So if the message says cheat console, we print it in game.
                bool isCheatMessage = message.ToString() != null && message.ToString().Contains("Cheat console");
                if (isCheatMessage)
                {
                    HintSystem.EnqueueMessage(message.ToString(), 3);
                }
                break;
        }
    }

    // Helper function to help determine what type of item (progression/Trap/Filler) was sent/received. Used to determine the in game text color.
    private static byte GetItemFlag(ItemInfo item)
    {
        // Helper.PrintToLog($"Item flags are: {item.Flags}");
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
            // The Collection edition doesn't have dark blue (6 in standalone) so we use Green (1)
            return (byte)(Addresses.GameVersion.Is64 ? 1 : 6);
        }
        if ((item.Flags & ItemFlags.None) == ItemFlags.None)
        {
            return 2; // 2 is Light Blue
        }
        return 5; // Default flag which is gray
    }

    private void InitializeDataStorage(string type, int value)
    {
        Session.DataStorage[Scope.Slot, type].Initialize(value);
    }

    // This function is used to update the value in Data Storage
    // It is currently used for map auto tracking and keeping track of deaths sent
    public void UpdateDataStorage(string type, int value)
    {
        Session.DataStorage[Scope.Slot, type] = value;
    }

    // This helper function is to read the value of a variable in Data Storage
    // This is currently used to keep track of deaths
    public int GetDataStorageValue(string type)
    {
        return Session.DataStorage[Scope.Slot, type];
    }

    // This function is what we use to send a deathlink packet to the server when the player is using deathlink
    public bool SendDeath()
    {
        return SendLinkPacket(
            "DeathLink",
            ref LastDeathLinkPacketTime,
            $"{Mod.GameInstance!.PlayerName} lost the fight to a death eater");
    }

    // This function is what we use to send a Knockback link packet to the server when the player is using knockback link
    public bool SendKnockBack()
    {
        return SendLinkPacket(
            "KnockbackLink",
            ref LastKnockbackLinkPacketTime,
            $"{Mod.GameInstance!.PlayerName} was hit by a curse.",
            new JObject
            {
                ["x"] = 0.0,
                ["y"] = 1.0,
                ["z"] = 0.0
            });
    }

    private bool SendLinkPacket(string tag, ref DateTime lastPacketTime, string cause, JObject? value = null)
    {
        var session = _session;
        if (!IsConnected || session == null)
        {
            Helper.PrintToLog($"Not connected to Archipelago server. Cannot send {tag} packet.");
            return false;
        }

        var now = DateTime.UtcNow;
        if (now - lastPacketTime < TimeSpan.FromSeconds(1))
            return true;

        var timestamp = now.ToUnixTimeStamp();
        var data = new Dictionary<string, JToken>
        {
            { "time", timestamp },
            { "source", Slot },
            { "cause", cause }
        };
        if (value is not null)
            data["value"] = value;

        var packet = new BouncePacket
        {
            Tags = [tag],
            Data = data
        };

        Helper.PrintToLog($"Sending {tag} Packet: {Slot}:: with time: {timestamp}");
        session.Socket.SendPacket(packet);
        lastPacketTime = now;
        return true;
    }

    // Passed to the AP helper to tell it what we want it to do when a Packet is received
    private void PacketReceived(ArchipelagoPacketBase packet)
    {
        switch (packet)
        {
            case BouncePacket bouncePacket:
                BouncePacketReceived(bouncePacket);
                break;
        }
    }

    // These are our variables to track the Deaths & Knockbacks received
    private double LastReceivedDeath = 0;
    private string LastReceivedDeathSource = string.Empty;
    private double LastReceivedKnockback = 0;
    private string LastReceivedKnockSource = string.Empty;

    private void BouncePacketReceived(BouncePacket packet)
    {
        if (Mod.Configuration?.ArchipelagoOptions.DeathLink == Config.DeathLinkTag.On)
            ProcessBouncePacket(packet, "DeathLink", ref LastReceivedDeath, ref LastReceivedDeathSource, (source, data) =>
            {
                var cause = data.TryGetValue("cause", out var causeObj)
                    ? causeObj?.ToString() ?? $"Death Received from {source}"
                    : $"Death Received from {source}";

                Mod.GameInstance!.Players?.ReceiveDeathLink(cause);
            });
        if (Mod.Configuration?.ArchipelagoOptions.KnockbackLink == Config.KnockbackLinkTag.On)
            ProcessBouncePacket(packet, "KnockbackLink", ref LastReceivedKnockback, ref LastReceivedKnockSource, (source, data) =>
            {
                var cause = data.TryGetValue("cause", out var causeObj)
                ? causeObj?.ToString() ?? $"Knockback Received from {source}"
                : $"Knockback Received from {source}";
                Mod.GameInstance!.Players?.ReceiveKnockbackLink(cause);
            });
    }

    // This function extracts the information from the packet and has several checks to determine if we should
    // give the player a death or knockback. 
    private static void ProcessBouncePacket(BouncePacket packet, string tag, ref double lastTime, ref string lastSource, Action<string, Dictionary<string, JToken>> handler)
    {
        // Checks if the packet tag matches the type we are checking for
        if (!packet.Tags.Contains(tag))
            return;
        if (!packet.Data.TryGetValue("source", out var sourceObj))
            return;
        var source = sourceObj?.ToString() ?? "Unknown";
        // Ignore packets sent by ourselves
        if (source == Mod.GameInstance?.PlayerName)
            return;
        if (!packet.Data.TryGetValue("time", out var timeObj) || timeObj is null)
            return;

        if (timeObj.Type != JTokenType.Integer && timeObj.Type != JTokenType.Float)
            return;

        var currentUnixTime = timeObj.Value<double>();
        var roundedUnixTime = Math.Round(currentUnixTime, MidpointRounding.AwayFromZero);

        if (lastTime != 0f && source == lastSource && Math.Abs(currentUnixTime - lastTime) <= 1.0)
        {
            Helper.PrintToLog($"Last Time: {lastTime}, Last Source: {lastSource}, Current Time: {roundedUnixTime}, Current source: {source}");
            return;
        }

        lastTime = roundedUnixTime;
        lastSource = source;

        if (packet.Data.TryGetValue("cause", out var causeObj))
        {
            var cause = causeObj?.ToString() ?? "Unknown";
            Helper.PrintToLog($"Received Bounce Packet with Tag: {tag} :: {cause}");
        }
        handler(source, packet.Data);
    }

    // This function is used to update our AP tags.
    // Used when the player updates their reloaded mod configuration (Port/slot/etc.)
    public void UpdateTags(string[] tags)
    {
        if (!IsConnected || _session == null)
        {
            Helper.PrintToLog("Not connected to Archipelago server. Cannot update tags.");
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