using LHP2_Archi_Mod.Addresses;

namespace LHP2_Archi_Mod;

public enum EffectType : ushort
{
    // Values to give the first state address which seems to be type (+ 0x54C)
    PurpleKnockback = 0x26,
    FocusKnockback = 0x100,
    LumosKnockback = 0x108,
    DiffindoKnockback = 0x10D,
    AguaKnockback = 0x248,
    Stupefy = 0x69,
    Immobulus = 0xA5,
    SlugulusEructo = 0xA7,
    Incarcerous = 0xF4,

    // Values to write in the second state address which seems to be related animation (+ 0x558)
    GivePlayerEffect = 0x19,
    KillPlayer = 0x31,
    Default = 0xFFFF,
}

public record class ReceivedEffect(string Reason, EffectType PlayerEffect)
{
    public string Reason = Reason;
    public EffectType PlayerEffect = PlayerEffect;
}

public unsafe class Player(byte* address)
{
    // Offsets to the player stucture in memory
    // They are different on between the 32 & 64 bit versions
    private static int PlayerStateOffset1 => Off.PlayerStateEffect;
    private static int PlayerStateOffset2 => Off.PlayerStateAnimation;
    private static int PlayerEffectTimerOffset => Off.PlayerEffectTimer;
    private static int PlayerMaxHealthOffset => Off.PlayerMaxHealth;
    private static int PlayerCurrentHealthOffset => Off.PlayerCurrentHealth;
    private static int PlayerDespawnedStateOffset => Off.PlayerDespawnedState;
    private static int PlayerControlFlagsOffset => Off.PlayerControlFlags;
    private static int PlayerDamageInvulnerabilityTimerOffset => Off.PlayerInvulnerabilityTimer;
    private static int PlayerDeathValueOffset => Off.PlayerDeathValue;

    private readonly byte* BaseAddress = address;
    private byte* PlayerStruct => *(byte**)BaseAddress;
    // This seems to be effect that the player receives
    private ushort* PlayerStateEffect => (ushort*)(PlayerStruct + PlayerStateOffset1);
    // This seems to be how the player is animation of the effect
    private ushort* PlayerStateAnimation => (ushort*)(PlayerStruct + PlayerStateOffset2);
    // This seems to be how long the effect/animation lasts (excluding death)
    private float* PlayerEffectTimer => (float*)(PlayerStruct + PlayerEffectTimerOffset);
    // This is the player's max health
    private byte* PlayerMaxHealth => PlayerStruct + PlayerMaxHealthOffset;
    // Player's Current Health TODO: Keeping for future damage link
    // private byte* PlayerCurrentHealth => PointerToPlayerStruct + PlayerCurrentHealthOffset; 

    public byte* GetAddress()
    {
        return PlayerStruct;
    }

    // This function checks the different player variables and states to determine if we can kill the player or give a negative effect.
    internal bool CanPlayerReceiveNegativeEffect(bool checkScreen = true)
    {
        if (BaseAddress == null || PlayerStruct == null)
        {
            Helper.PrintToLog("Cannot receive negative effect: PointerToPlayerStruct is null.");
            return false;
        }

        // Check to see if the player has another animation rn (can be jumping, doesn't count walking/running)
        if (*PlayerStateAnimation != (ushort)EffectType.Default) // Player isn't performing any animation
        {
            return false;
        }

        byte* isPlayerDead = PlayerStruct + PlayerDespawnedStateOffset;
        if (*isPlayerDead == 3) // 3 indicates the player is despawned. Lasts just as long as the respawn timer
        {
            return false;
        }

        byte* isPlayerControllable = PlayerStruct + PlayerControlFlagsOffset;
        if (Helper.IsBitSet(isPlayerControllable, 3))
        {
            return false;
        }

        // Player has less than 8 health, which means they are on a rideable
        if (*PlayerMaxHealth < 8)
        {
            return false;
        }

        // We don't want the player to die during a duel, so check if the camera state indicates a duel
        byte* duelingCameraState = *(byte**)Addr.DuelCameraPtr + Off.DuelCameraState;
        if (*duelingCameraState == 1)
        {
            return false;
        }

        // Check if the player spawn timer is running (only care if it is higher than 2)
        float* damageInvulnerabilityTimer = (float*)(PlayerStruct + PlayerDamageInvulnerabilityTimerOffset);
        if (*damageInvulnerabilityTimer > 2) // Set to 2 cause changing map is 3 seconds and changing character is 2.5 seconds
        {
            return false;
        }

        // Check if there is anything else on screen (i.e., hub cutscene, etc.)
        // checkScreen false: the death message itself is on screen when the deferred death runs
        if (checkScreen)
        {
            (bool nothingOnScreen, bool hubCutscene) = HintSystem.GetScreenAndCutsceneState();
            if (!nothingOnScreen || !hubCutscene)
            {
                return false;
            }
        }

        int deathValue = *(int*)(PlayerStruct + PlayerDeathValueOffset);
        ushort shortDeathValue = (ushort)(deathValue & 0xFFFF);
        if (shortDeathValue == 0x300 || shortDeathValue == 0x301 || shortDeathValue == 0x302)
        {
            if (checkScreen)
                Helper.PrintToLog("Player can Receive Effect");
            return true;
        }
        Helper.PrintToLog("All Checks failed. Can't queue");
        return false;
    }

    internal bool IsPlayerNull()
    {
        if (BaseAddress == null || PlayerStruct == null)
        {
            // Helper.PrintToLog("Cannot receive negative effect: Player is null.");
            return true;
        }
        return false;
    }

    // Writes to the "type of effect" received by the player and sets the timer
    internal void WriteToPlayerEffectState(EffectType EffectType, float time, EffectType Animation = EffectType.GivePlayerEffect)
    {
        if (!IsPlayerNull())
        {
            *PlayerStateEffect = (ushort)EffectType;
            *PlayerEffectTimer = time;
            WriteToPlayerAnimationState(Animation);
        }
    }

    // Writes to the "Animation" address state
    internal void WriteToPlayerAnimationState(EffectType value)
    {
        if (!IsPlayerNull())
            *PlayerStateAnimation = (ushort)value;
    }
}

public unsafe class PlayerHandler(byte* P1BaseAddress, byte* P2BaseAddress, byte* P3BaseAddress)
{
    private readonly Player Player1 = new(P1BaseAddress);
    private readonly Player Player2 = new(P2BaseAddress);
    // Player3 should be null when in level which our write to state should catch & skip
    private readonly Player Player3 = new(P3BaseAddress);


    // Lock and Variable to ensure that Deaths aren't sent when we receive death
    private readonly object _receivedDeathLock = new();
    private bool _receivedDeath;

    // Variables and functions relating to receiving a negative effect
    private int _receiveDeathAmnesty = 0;
    private readonly Queue<ReceivedEffect> _inboundEffectQueue = new();
    private readonly object _inboundEffectQueueLock = new();
    private bool _isProcessingInboundQueue;

    private const float TrapTime = 5f;
    private const float KnockbackTime = 1f;

    public void QueueInboundEffect(string cause, EffectType effectType)
    {
        ReceivedEffect effect = new(cause, effectType);
        lock (_inboundEffectQueueLock)
        {
            _inboundEffectQueue.Enqueue(effect);
            if (_isProcessingInboundQueue)
            {
                return;
            }

            _isProcessingInboundQueue = true;
        }

        StartBackgroundProcessor(ProcessInboundEffectQueue, "InboundEffectProcessor");
    }

    private static readonly EffectType[] Traps = [EffectType.Stupefy, EffectType.Incarcerous, EffectType.Immobulus, EffectType.SlugulusEructo];

    private static readonly EffectType[] Knockback = [EffectType.AguaKnockback, EffectType.DiffindoKnockback, EffectType.FocusKnockback, EffectType.LumosKnockback, EffectType.PurpleKnockback];

    private void ProcessInboundEffectQueue()
    {
        while (true)
        {
            ReceivedEffect? nextEffect;
            lock (_inboundEffectQueueLock)
            {
                // Check to see if there is anything in the queue and dequeue if there is
                if (_inboundEffectQueue.Count == 0)
                {
                    _isProcessingInboundQueue = false;
                    return;
                }

                nextEffect = _inboundEffectQueue.Dequeue();
            }

            // Check if player 1 & player 2 can receive the effect
            if (!Player1.CanPlayerReceiveNegativeEffect() || !Player2.CanPlayerReceiveNegativeEffect())
            {
                lock (_inboundEffectQueueLock)
                {
                    _inboundEffectQueue.Enqueue(nextEffect);
                }
                Thread.Sleep(100);
                continue;
            }

            // If it is a deathlink, kill the player
            if (nextEffect.PlayerEffect == EffectType.KillPlayer)
            {
                ProcessInboundDeathLink(nextEffect.Reason);
                continue;
            }

            // Determine the time length based on the type
            float time = Traps.Contains(nextEffect.PlayerEffect) ? TrapTime : KnockbackTime;

            // Give Player1 & Player2 the effect.
            Player1.WriteToPlayerEffectState(nextEffect.PlayerEffect, time);
            Player2.WriteToPlayerEffectState(nextEffect.PlayerEffect, time);
            Player3.WriteToPlayerEffectState(nextEffect.PlayerEffect, time);

            // If it is a knockback, print the message in game
            if (Knockback.Contains(nextEffect.PlayerEffect))
            {
                HintSystem.AddInterruptedMessageToFront(nextEffect.Reason, 0);
            }
        }
    }

    private void ProcessInboundDeathLink(string reason)
    {
        lock (_receivedDeathLock)
        {
            _receivedDeath = true;
        }
        string deathLinkMessage = reason;

        // If player still has amnesty, skip the death
        if (_receiveDeathAmnesty > 0)
        {
            _receiveDeathAmnesty--;
            Mod.LHP2_AP!.UpdateDataStorage("deathLinkAmnestyReceive", _receiveDeathAmnesty);
            HintSystem.AddInterruptedMessageToFront($"{deathLinkMessage}. Ignored due to amnesty. Remaining amnesty: {_receiveDeathAmnesty}", 0);
            Helper.PrintToLog($" Death Link received but ignored due to amnesty. Remaining amnesty: {_receiveDeathAmnesty}");

            lock (_receivedDeathLock)
            {
                _receivedDeath = false;
            }
            return;
        }
        if (_receiveDeathAmnesty == 0)
        {
            int amnesty = Mod.LHP2_AP!.SlotDataInstance!.DeathLinkAmnesty;
            if (amnesty < 0)
            {
                amnesty = 0;
            }
            Mod.LHP2_AP!.UpdateDataStorage("deathLinkAmnestyReceive", amnesty);
            _receiveDeathAmnesty = amnesty;
        }

        HintSystem.AddInterruptedMessageToFront($"{deathLinkMessage}", 0);
        Helper.PrintToLog($"{deathLinkMessage}.");
        KillPlayer();
    }

    // This function dicatates what we want to happen when a Death is received
    public void ReceiveDeathLink(string reason)
    {
        QueueInboundEffect(reason, EffectType.KillPlayer);
        Helper.PrintToLog($"Death Link queued: {reason}.");
    }

    // This function dictates what we want to happen when a knockback is received
    public void ReceiveKnockbackLink(string reason)
    {
        // Choose a random knockback effect
        EffectType random = Knockback[Random.Shared.Next(Knockback.Length)];
        QueueInboundEffect(reason, random);
        Helper.PrintToLog($"Knockback Link queued: {reason}");
    }

    public void ReceiveTrap(int itemID)
    {
        if (itemID > 804 || itemID < 800)
            return;

        EffectType trap = itemID switch
        {
            800 => EffectType.Stupefy,
            801 => EffectType.Immobulus,
            802 => EffectType.SlugulusEructo,
            _ => EffectType.Incarcerous,
        };
        QueueInboundEffect("trap", trap);
        Helper.PrintToLog($"Trap queued. ID: {itemID}");
    }


    public void KillPlayer()
    {
        if (GameVersion.Is64)
        {
            KillPlayer64();
            return;
        }

        try
        {
            // // Keeping for future Damage link
            // IntPtr damagePlayerAddress;
            // var damagePlayer = Mod._hooks!.CreateWrapper<DamagePlayer>((long)(Mod.BaseAddress + 0x416A20), out damagePlayerAddress);
            // damagePlayer(playerAddress, 8);

            var reduceStudTotalFunction = Mod._hooks!.CreateWrapper<Game.LoseStuds>(
                (long)Addr.LoseStudsFunction,
                out nint loseStudsAddress
            );

            var spawnStudFunction = Mod._hooks!.CreateWrapper<Game.StudDropSpawner>(
                (long)Addr.StudDropSpawnerFunction,
                out nint spawnStudsAddress
            );

            // Helper.PrintToLog($"Player Death Function Address: 0x{(nuint)deathWrapperAddress:X}");
            Helper.PrintToLog($"Player Lose Studs Function Address: 0x{(nuint)loseStudsAddress:X}");
            Helper.PrintToLog($"Player Spawn Studs Function Address: 0x{(nuint)spawnStudsAddress:X}");

            if (reduceStudTotalFunction == null)
            {
                Helper.PrintToLog("KillPlayer aborted: LoseStuds wrapper is null.");
                return;
            }

            if (spawnStudFunction == null)
            {
                Helper.PrintToLog("KillPlayer aborted: StudDropSpawner wrapper is null.");
                return;
            }

            byte* player1Address = Player1.GetAddress();
            byte* player2Address = Player2.GetAddress();

            // if (player1Address == null || player2Address == null)
            // {
            //     Helper.PrintToLog("KillPlayer aborted: PointerToPlayerStruct is null.");
            // }

            // Get number of studs lost, only cause Player 1 to lose studs
            uint studsLost = reduceStudTotalFunction((int)player1Address, 1);
            Helper.PrintToLog($"Player Studs Lost: {studsLost}");

            Player1.WriteToPlayerAnimationState(EffectType.KillPlayer);
            Player2.WriteToPlayerAnimationState(EffectType.KillPlayer);
            Player3.WriteToPlayerAnimationState(EffectType.KillPlayer);

            if (studsLost == 0)
            {
                Helper.PrintToLog("No studs lost, skipping stud spawn.");
                return;
            }

            int worldObj = *(int*)Addr.WorldObjectPtr;
            Helper.PrintToLog($"World Object: 0x{(nuint)worldObj:X}");

            uint studLow = studsLost;
            uint studHigh = 0; // Current setup has stud loss capped at 2k (I think) so this should never be needed

            IntPtr unknownPlayerPtr0 = (int)player1Address + Off.PlayerStudDropPosition;

            if (unknownPlayerPtr0 == IntPtr.Zero)
            {
                Helper.PrintToLog("KillPlayer aborted: unknownPlayerPtr0 is null.");
                return;
            }

            int unknownPlayerInt = *(player1Address + Off.PlayerDeathValue);
            float unknownPlayerFloat = *(float*)(player1Address + Off.PlayerStudDropFloat);
            Helper.PrintToLog($"Unknown Player Ptr0: 0x{(nuint)unknownPlayerPtr0:X}");
            Helper.PrintToLog($"Unknown Player Int: {unknownPlayerInt}");
            Helper.PrintToLog($"Unknown Player Float: {unknownPlayerFloat}");

            spawnStudFunction(
                worldObj, studLow, studHigh, 0, 0, 0,
                unknownPlayerPtr0, 0, 0, unknownPlayerInt, 1.0f,
                unknownPlayerFloat, 0.0f, 1, 0, 0, 0, 0
            );
        }
        catch (Exception ex)
        {
            Helper.PrintToLog($"Exception during KillPlayer: {ex.Message}");
            Helper.PrintToLog($"Stack Trace: {ex.StackTrace}");
        }
    }

    // 64-bit: the game's stud functions crash off its thread, so the death runs on the next frame
    private volatile bool _pendingKill64;

    private void KillPlayer64()
    {
        _pendingKill64 = true;
        // Wait for the frame to apply it: a death queued meanwhile would merge into this one
        while (_pendingKill64)
            Thread.Sleep(10);
    }

    // Called by the per-frame hook, on the game thread
    public void RunPendingKill64()
    {
        if (!_pendingKill64)
            return;
        byte* player1Address = Player1.GetAddress();
        byte* player2Address = Player1.GetAddress();
        if (player1Address == null || player2Address == null)
        {
            _pendingKill64 = false;
            Helper.PrintToLog("KillPlayer aborted: PointerToPlayerStruct is null.");
            return;
        }

        // Deferred past a menu or a load: the player may no longer be able to die, retry next frame
        if (!Player1.CanPlayerReceiveNegativeEffect(checkScreen: false) || !Player2.CanPlayerReceiveNegativeEffect(checkScreen: false))
            return;
        _pendingKill64 = false;
        try
        {

            if (Addr.LoseStudsFunction == 0 || Addr.StudDropSpawnerFunction == 0 || Addr.WorldObjectPtr == 0)
            {
                Helper.PrintToLog("LoseStuds, StudDropSpawner or the world object not found: death only.");
                Player1.WriteToPlayerAnimationState(EffectType.KillPlayer);
                Player2.WriteToPlayerAnimationState(EffectType.KillPlayer);
                Player3.WriteToPlayerAnimationState(EffectType.KillPlayer);
                return;
            }

            var loseStuds = (delegate* unmanaged<nint, int, ulong>)Addr.LoseStudsFunction;
            ulong studsLost = loseStuds((nint)player1Address, 1);
            Helper.PrintToLog($"Player Studs Lost: {studsLost}");

            Player1.WriteToPlayerAnimationState(EffectType.KillPlayer);
            Player2.WriteToPlayerAnimationState(EffectType.KillPlayer);
            Player3.WriteToPlayerAnimationState(EffectType.KillPlayer);

            nint worldObj = *(nint*)Addr.WorldObjectPtr;
            if (studsLost == 0 || worldObj == 0)
                return;

            nint studDropPosition = (nint)(player1Address + Off.PlayerStudDropPosition);
            int deathValue = *(player1Address + Off.PlayerDeathValue);
            float playerFloat = *(float*)(player1Address + Off.PlayerStudDropFloat);
            var spawner = (delegate* unmanaged<nint, ulong, int, long, uint, long, long, long, int, float, float, long, int, int, byte, byte, int, void>)Addr.StudDropSpawnerFunction;
            spawner(worldObj, studsLost, 0, 0, 0, studDropPosition, 0, 0, deathValue, 1.0f, playerFloat, 0, 1, 0, 0, 0, 0);
        }
        catch (Exception ex)
        {
            Helper.PrintToLog($"Exception during KillPlayer: {ex.Message}");
        }
    }

    private static void StartBackgroundProcessor(Action action, string name)
    {
        new Thread(() => action())
        {
            IsBackground = true,
            Name = name
        }.Start();
    }


    // Functions and variables relating to sending deaths when the player dies
    private readonly Queue<int> _outboundDeathLinkQueue = new();
    private readonly object _outboundDeathLinkQueueLock = new();
    private int _sendDeathAmnesty = 0;
    public void SendPlayerDeath()
    {
        lock (_receivedDeathLock)
        {
            if (_receivedDeath)
            {
                Helper.PrintToLog("Death Due to Death Received. Skipping");
                _receivedDeath = false;
                return;
            }
        }
        if (_sendDeathAmnesty > 0)
        {
            _sendDeathAmnesty--;
            Mod.LHP2_AP!.UpdateDataStorage("deathLinkAmnestySend", _sendDeathAmnesty);
            HintSystem.AddInterruptedMessageToFront($"Sent Death ignored due to amnesty. Remaining amnesty: {_sendDeathAmnesty}", 0);
            Helper.PrintToLog($"Sent Death ignored due to amnesty. Remaining amnesty: {_sendDeathAmnesty}");
            return;
        }
        if (_sendDeathAmnesty == 0)
        {
            int amnesty = Mod.LHP2_AP!.SlotDataInstance!.DeathLinkAmnesty;
            if (amnesty < 0)
            {
                amnesty = 0;
            }
            Mod.LHP2_AP!.UpdateDataStorage("deathLinkAmnestySend", amnesty);
            _sendDeathAmnesty = amnesty;
        }
        QueueOutboundDeathLink();
    }

    private readonly Queue<int> _outboundKnockbackLinkQueue = new();
    private readonly object _outboundKnockbackLinkQueueLock = new();

    public void SendPlayerKnockback()
    {
        QueueOutboundKnockbackLink();
    }

    // This variable is used to count the number of deaths that the player has sent. Additionally, it is a unique identifier for queued deathlinks
    private static int _nextOutboundDeathLinkId;
    // bool variable to keep track of whether the outbound deathlink background thread is running
    // We don't want multiple of the same threads to start if the player disconnects from the server temporarily
    private bool _isProcessingOutboundDeathLinks;

    // This function increments the death count, adds the death to the outbound queue, prints a message indicating
    // how many deaths the player caused, and updates the death count in data storage
    private void QueueOutboundDeathLink()
    {
        int id;
        lock (_outboundDeathLinkQueueLock)
        {
            id = ++_nextOutboundDeathLinkId;
            _outboundDeathLinkQueue.Enqueue(id);
            if (_isProcessingOutboundDeathLinks)
            {
                HintSystem.AddInterruptedMessageToFront($"Sending Death. You have caused {id} deaths", 0);
                Mod.LHP2_AP!.UpdateDataStorage("deathCount", id);
                return;
            }

            _isProcessingOutboundDeathLinks = true;
        }
        HintSystem.AddInterruptedMessageToFront($"Sending Death. You have caused {id} deaths", 0);
        Mod.LHP2_AP!.UpdateDataStorage("deathCount", id);
        StartBackgroundProcessor(ProcessOutboundDeathLinkQueue, "OutboundDeathLinkProcessor");
    }

    private static int _nextOutboundKnockbackLinkId;
    private bool _isProcessingOutboundKnockbackLinks;

    private void QueueOutboundKnockbackLink()
    {
        int id;
        lock (_outboundKnockbackLinkQueueLock)
        {
            id = ++_nextOutboundKnockbackLinkId;
            _outboundKnockbackLinkQueue.Enqueue(id);
            if (_isProcessingOutboundKnockbackLinks)
            {
                HintSystem.AddInterruptedMessageToFront($"Sending Knockback", 0);
                return;
            }

            _isProcessingOutboundKnockbackLinks = true;
        }
        HintSystem.AddInterruptedMessageToFront($"Sending Knockback", 0);
        StartBackgroundProcessor(ProcessOutboundKnockbackLinkQueue, "OutboundKnockbackLinkProcessor");

    }

    // This helper function sets the death count in between sessions
    public static void InitiateDeathLinkCount(int count)
    {
        _nextOutboundDeathLinkId = count;
    }

    // helper function sets the death link amnesty in between sessions
    public void InitiateDeathLinkAmnesty(int sentCount, int receivedCount)
    {
        _sendDeathAmnesty = sentCount;
        _receiveDeathAmnesty = receivedCount;
    }

    private void ProcessOutboundDeathLinkQueue()
    {
        while (true)
        {
            int? nextDeath;
            lock (_outboundDeathLinkQueueLock)
            {
                if (_outboundDeathLinkQueue.Count == 0)
                {
                    _isProcessingOutboundDeathLinks = false;
                    return;
                }

                nextDeath = _outboundDeathLinkQueue.Dequeue();
            }

            if (!Mod.LHP2_AP!.SendDeath())
            {
                lock (_outboundDeathLinkQueueLock)
                {
                    _outboundDeathLinkQueue.Enqueue(nextDeath.Value);
                }

                Thread.Sleep(1000);
                continue;
            }
        }
    }

    private void ProcessOutboundKnockbackLinkQueue()
    {
        while (true)
        {
            int? nextKnockback;
            lock (_outboundKnockbackLinkQueueLock)
            {
                if (_outboundKnockbackLinkQueue.Count == 0)
                {
                    _isProcessingOutboundKnockbackLinks = false;
                    return;
                }

                nextKnockback = _outboundKnockbackLinkQueue.Dequeue();
            }

            if (!Mod.LHP2_AP!.SendKnockBack())
            {
                lock (_outboundKnockbackLinkQueueLock)
                {
                    _outboundKnockbackLinkQueue.Enqueue(nextKnockback.Value);
                }

                Thread.Sleep(1000);
                continue;
            }
        }
    }
}
