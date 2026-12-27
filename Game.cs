using Reloaded.Memory;
using Reloaded.Memory.Interfaces;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X86;
using System.Numerics;
using LHP2_Archi_Mod.Configuration;
using LHP2_Archi_Mod.Addresses;
using LHP2_Archi_Mod.Collection64;
using Archipelago.MultiClient.Net.MessageLog.Messages;

namespace LHP2_Archi_Mod;

public class Game
{
    /*
    Main class that handles all of the game hooks that we implement, variables we watch, & send/receive items.
    Current implementation of the LHP2 Archipelago has the player syncs up to the received items and/or checked
    locations based on what the player is doing (i.e. in a shop, in the hub, in a level, etc.). Most of this is
    managed with game hooks. Generally we only sync up on state changes (i.e. map update, menu opened, shop opened, etc.) 
    unless it is a priority item like spells.
    */

    // This lock is used for PrevInShop, PrevInLevelSelect, PrevInMenu because of the Hint System
    public readonly object StateLock = new();
    // This lock is used for MapID and PrevMapID because of background threads
    public readonly object MapLock = new();
    public int PrevLevelID { get; private set; } = -1;
    public int LevelID { get; private set; } = -1;
    public int PrevMapID { get; private set; } = -1;
    public int MapID { get; private set; } = -1;
    public int MapID2 { get; private set; } = -1; // This is used for ths shop text because it constantly prints and could cause deadlocks
    public int MapID3 { get; private set; } = -1; // This is used for ths shop text because it constantly prints and could cause deadlocks
    public bool PrevInShop { get; private set; } = false;
    public bool PrevInShop2 { get; private set; } = false; // This is used for ths shop text because it constantly prints and could cause deadlocks
    public bool PrevInLevelSelect { get; private set; } = false;
    public bool PrevInMenu { get; private set; } = false;
    public int CurrentP1CharID { get; private set; } = 0;
    public int CurrentP2CharID { get; private set; } = 0;
    private static readonly int[] LeakyMapIDs = [368, 374, 380, 386];
    private static readonly int[] JokeShopMapIDs = [369, 375, 383, 387];
    private static readonly int[] KnockturnMapIDs = [367, 373, 379, 385];
    private static readonly int[] MadamMalkinMapIDs = [366, 372, 378, 382];
    // Fake map ID offset so the tracker shows the Collection's Malkin's layout (DLC characters)
    private const int DLCShopTrackerMapOffset = 10000;
    private static readonly int[] DuelingMapIDs = [44, 73, 137, 157, 207, 223, 309, 324];
    private static readonly int[] FinalLevelMapIDs = [351, 339, 334, 329, 318, 308, 246, 235, 227, 220, 217, 207, 165, 156, 152, 148, 143, 137, 82, 73, 65, 58, 51, 44];
    private static readonly string[] FastTravelRequests = ["Y5LOND", "Y6LOND", "Y7LOND", "Y8LOND", "Y5FOYE", "Y6FOYE", "Y7FOYE", "Y8FOYE", "Y5QUAD", "Y6QUAD", "Y7QUAD", "Y8QUAD", "Y5GROU", "Y6GROU", "Y7GROU", "Y8GROU", "Y5DIVI", "Y6DIVI", "Y7DIVI", "Y8DIVI", "Y5ROOM", "Y6ROOM", "Y7ROOM", "Y8ROOM", "Y6HOGS", "Y7HOGS", "Y8HOGS"];
    public const int tokenOffset = 213;
    public const int levelOffset = 450;
    public const int SIPOffset = 475;
    public const int HubSIPOffset = 499;
    public const int GryfCrestOffset = 550;
    public const int SlythCrestOffset = 574;
    public const int RavenCrestOffset = 598;
    public const int HuffleCrestOffset = 622;
    public const int TrueWizardOffset = 675;
    public const int GoldBrickPurchOffset = 700;
    public const int HubGBOffset = 716;
    public const int RedBrickCollectOffset = 900;
    public const int RedBrickPurchOffset = 950;
    public const int SpellPurchOffset = 975;
    public const int MaxItemID = CharacterHandler.DLCCharacterOffset + 9; // DLC last
    public string PlayerName = "";
    public PlayerHandler? Players;


    // Used to check if the game menu is loaded before connecting and trying to set up hooks
    public static void IsGameLoaded()
    {
        Helper.PrintToLog("Checking to see if game is loaded");
        int rewriteNumber = 0;
        while (!IsMenuLoaded())
        {
            if (rewriteNumber % 10 == 0)
                Helper.PrintToLog("Waiting for menu to load");
            rewriteNumber++;
            Thread.Sleep(500);
        }
    }

    // Helper Function to check if menu is loaded or player is controllable
    // TODO: Currently broken out cause we previously checked to see if save file was loaded as part of setup
    private static DateTime? _mainMenuSeenAt;

    public static unsafe bool IsMenuLoaded()
    {
        try
        {
            if (Mod.GameInstance!.LevelID > 0)
                return true;
            byte** basePtr = (byte**)Addr.MainMenuPtr;
            if (basePtr == null || *basePtr == null)
                return false;

            if (Off.MenuLoadedFlag < 0)
            {
                // 64-bit: no "menu loaded" byte, wait for menu and map tables to be stable
                int gameMapId = *(int*)Addr.MapID;
                bool mapsReady = *(nuint*)Addr.MapY5Ptr != 0 && *(nuint*)Addr.MapY8Ptr != 0
                    && *(nuint*)Addr.MapDarkTimesPtr != 0 && *(nuint*)Addr.MapY5DiagonPtr != 0;
                if (gameMapId != 402 || !mapsReady)
                {
                    _mainMenuSeenAt = null;
                    return false;
                }
                _mainMenuSeenAt ??= DateTime.UtcNow;
                return DateTime.UtcNow - _mainMenuSeenAt.Value > TimeSpan.FromSeconds(2);
            }

            byte* finalPtr = *basePtr + Off.MenuLoadedFlag;
            if (finalPtr == null)
                return false;

            return *finalPtr != 0;
        }
        catch (Exception ex)
        {
            Helper.PrintToLog($"Error in checking if menu is loaded: {ex.Message}");
            return false;
        }
    }

    public static unsafe bool IsPlayerControllable()
    {
        try
        {
            byte** basePtr = (byte**)Addr.PlayerControllablePtr;
            if (basePtr == null || *basePtr == null)
                return false;

            byte* finalPtr = *basePtr + Off.PlayerControllableFlag;
            if (finalPtr == null)
                return false;

            return *finalPtr == 1;
        }
        catch (Exception ex)
        {
            Helper.PrintToLog($"Error in InGame check: {ex.Message}");
            return false;
        }
    }

    // After Connecting, this function reads initial game variables and NOPs code that we don't want running
    public static unsafe void ModifyInstructions()
    {
        // Read initial game values upon connecting
        Mod.GameInstance!.LevelID = Memory.Instance.Read<int>(Addr.LevelID);
        int mapID;
        mapID = Memory.Instance.Read<int>(Addr.MapID);
        lock (Mod.GameInstance!.MapLock)
        {
            Mod.GameInstance!.MapID = mapID;
            Mod.GameInstance!.PrevMapID = mapID;
        }
        Helper.PrintToLog($"Initial mapID: {mapID}, Initial levelID: {Mod.GameInstance!.LevelID}");
        Mod.GameInstance!.PrevLevelID = Mod.GameInstance!.LevelID;

        WriteN0CUT5Flag();

        if (GameVersion.Is64)
        {
            // 64-bit: same patches, at the Collection's sites
            HooksX64.ApplyPatches();
        }
        else
        {
            ApplyPatches32();
        }
        // Change Dark Times Map Constant
        HubHandler.InitializeGameMaps();
        HubHandler.UpdateDarkTimesMap();

        Shops.SetShopPrices(Mod.LHP2_AP!.SlotDataInstance!.CheaperShops);
        Shops.SetShopPointers();
        SpellHandler.LockBoxes();

        Mod.GameInstance!.Players = new PlayerHandler((byte*)Addr.Player1Ptr, (byte*)Addr.Player2Ptr, (byte*)Addr.Player3Ptr);

        int deathCount = Mod.LHP2_AP!.GetDataStorageValue("deathCount");
        Helper.PrintToLog($"Setting Death Count: {deathCount}");
        PlayerHandler.InitiateDeathLinkCount(deathCount);

        int sendDeathLinkAmnesty = Mod.LHP2_AP!.GetDataStorageValue("deathLinkAmnestySend");
        int receiveDeathLinkAmnesty = Mod.LHP2_AP!.GetDataStorageValue("deathLinkAmnestyReceive");
        if (sendDeathLinkAmnesty < 0)
        {
            sendDeathLinkAmnesty = 0;
        }
        if (receiveDeathLinkAmnesty < 0)
        {
            receiveDeathLinkAmnesty = 0;
        }
        Helper.PrintToLog($"Setting Amnesty. Sending: {sendDeathLinkAmnesty}. Receiving: {receiveDeathLinkAmnesty}");
        Mod.GameInstance!.Players.InitiateDeathLinkAmnesty(sendDeathLinkAmnesty, receiveDeathLinkAmnesty);
    }

    // NOPs and patches of the original 32-bit exe (unchanged)
    private static void ApplyPatches32()
    {
        // NOP Gold Brick Amount Corrector #1
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x332694, [0x90, 0x90, 0x90, 0x90, 0x90, 0x90]);
        // NOP Gold Brick Amount Corrector #2
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x42EB8B, [0x90, 0x90, 0x90]);
        // NOP Gold Brick Amount Corrector #3 (Only runs when 200+)
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x42EB90, [0x90, 0x90, 0x90]);

        // Removes the games check to see if player is in Freeplay mode and forces the game to 
        // always checking individual level completion to enable save and exit
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x40A264, [0x90, 0x90, 0x90, 0x90, 0x90, 0x90]);

        // Unlock Current Level Story
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x4B817E, [0x90, 0x90, 0x90, 0x90, 0x90]);
        // // Unlock Current Level Freeplay
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x4B8165, [0x90, 0x90, 0x90, 0x90, 0x90]);
        //NOP Unlock Next Story Level
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x4B809C, [0x90, 0x90, 0x90, 0x90, 0x90]);

        // NOP Hint System
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x3C733D, [0x90, 0x90, 0x90, 0x90, 0x90, 0x90]);
        // NOP Call to Hint System that doesn't clear old value
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x43D212, [0x90, 0x90, 0x90, 0x90, 0x90]);
        // NOP Resetting the Hint Color to 2 when walking through a door
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x3C7274, [0x90, 0x90, 0x90, 0x90, 0x90, 0x90, 0x90]);
        // NOP Changing the hint color
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x3C73C4, [0x90, 0x90, 0x90, 0x90, 0x90, 0x90]);
        // NOP Resetting the Hint Color to 2 when walking through a door
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x3C73B9, [0x90, 0x90, 0x90, 0x90, 0x90, 0x90, 0x90]);
        // NOP Resetting Hint message constantly if the pets are out
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x3C732C, [0x90, 0x90, 0x90, 0x90, 0x90, 0x90]);

        // NOP Jump past check of spell unlocks in Specs lesson - Animation 1
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x3EECC, [0x90, 0x90]);
        // NOP Jump past check of spell unlocks in Specs lesson - Animation 2
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x3EF6C, [0x90, 0x90]);
        // NOP Jump past check of spell unlocks in Specs lesson - If ability active
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x6C497, [0x90, 0x90]);

        // NOP Code that checks to see if a cheat code has already been entered (duplicate codes)
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x3A55F2, [0x90, 0x90]);

        // NOP Code that forces to Dark Times upon save reload
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x3CB61, [0x90, 0x90]);

        // NOP Code that checks to see if you are in Herm Bag Lesson
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x41F9E, [0x90, 0x90]);

        // NOP Code that writes spells to Minifig file
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x4400D, [0x90, 0x90, 0x90]); // mov static into minifig part 1
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x44010, [0x90, 0x90, 0x90]); // mov static into minifig part 2
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x43DD5, [0x90, 0x90, 0x90]); // clears out all spells except green part 1
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x43DD8, [0x90, 0x90, 0x90]); // clears out all spells except green part 2
        Memory.Instance.SafeWrite(Mod.BaseAddress + 0x45BD1, [0xFF]); // And code that messes with green spells turning off
    }

    // This function turns on the N0CUT5 Cheat Code so cutscenes don't show
    public static unsafe void WriteN0CUT5Flag()
    {
        // Pointer read at its real size (an int* would truncate it on 64-bit)
        nuint* cutsceneBaseAddress = (nuint*)Addr.CheatBasePtr;
        if (cutsceneBaseAddress == null || *cutsceneBaseAddress == 0)
        {
            Helper.PrintToLog("N0CUT5 flag: cheat base pointer is null, flag not written.");
            return;
        }
        nuint ptr = *cutsceneBaseAddress + (nuint)Off.N0CUT5Flag;

        // Write N0CUT5 flag to game
        Memory.Instance.SafeWrite(ptr, [0x01]);
    }

    /* 
    This function blocks the code that checks if lesson has been completed while in the lesson
    thus allowing the player to return to diagon. Also prevents the game from showing that you completed the lesson
    Currently only used to prevent the game from constantly showing you unlocked apparition
    WARNING: DADA, Specs, Agua, & Reducto Lessons softlock if this is enabled during those lessons
    */
    // public static void LessonReturnToHubNOP()
    // {
    //     // Allows Return to Diagon Alley in Abilities Lessons (Thestral Forest) 
    //     Memory.Instance.SafeWrite(Mod.BaseAddress + 0x161D1, [0x90, 0x90, 0x90, 0x90, 0x90, 0x90]);
    //     Memory.Instance.SafeWrite(Mod.BaseAddress + 0x40F42, [0x90, 0x90, 0x90, 0x90, 0x90, 0x90]);
    //     // Allows Return to Diagon Alley in Spell Lessons (Diffindo)
    //     Memory.Instance.SafeWrite(Mod.BaseAddress + 0x33355A, [0x90, 0x90]);
    // }

    // Restores the code effects from the function above to original behavior.
    // public static void LessonRestoreReturnToHub()
    // {
    //     Memory.Instance.SafeWrite(Mod.BaseAddress + 0x161D1, [0x0F, 0x84, 0x2D, 0xFF, 0xFF, 0xFF]); // harry2.exe+161D1 - 0F84 2DFFFFFF
    //     Memory.Instance.SafeWrite(Mod.BaseAddress + 0x40F42, [0x0F, 0x84, 0xE3, 0x01, 0x00, 0x00]); // harry2.exe+40F42 - 0F84 E3010000        
    //     Memory.Instance.SafeWrite(Mod.BaseAddress + 0x33355A, [0x74, 0x03]); //harry2.exe+33355A - 74 03                
    // }

    // Main function that handles updating the game state to match items or locations.
    public static void ManageItem(int ItemID)
    {

        LevelHandler.LevelData level;

        switch (ItemID)
        {
            case < 213: // Handle Character
                CharacterHandler.UnlockCharacter(ItemID);
                break;
            case < 426: // Handle Token
                int token = ItemID - tokenOffset;
                CharacterHandler.UnlockToken(token);
                break;
            case < 450: // Handle Horcrux
                break;
            case < 475: // Handle Level Unlock
                level = LevelHandler.ConvertIDToLeveData(ItemID - levelOffset);
                LevelHandler.UnlockLevel(level);
                break;
            case < 499: // Handle In Level Student in Peril
                level = LevelHandler.ConvertIDToLeveData(ItemID - SIPOffset);
                LevelHandler.UnlockStudentInPeril(level);
                break;
            case < 550: // Handle Hub SIP
                HubHandler.UnlockHubSIP(ItemID - HubSIPOffset);
                break;
            case < 574: // Handle Gryffindor Crests
                level = LevelHandler.ConvertIDToLeveData(ItemID - GryfCrestOffset);
                LevelHandler.UnlockGryffindorCrest(level);
                break;
            case < 598: // Handle Slytherin Crests
                level = LevelHandler.ConvertIDToLeveData(ItemID - SlythCrestOffset);
                LevelHandler.UnlockSlytherinCrest(level);
                break;
            case < 622: // Handle Ravenclaw Crests
                level = LevelHandler.ConvertIDToLeveData(ItemID - RavenCrestOffset);
                LevelHandler.UnlockRavenclawCrest(level);
                break;
            case < 646: // Handle Hufflepuff Crests
                level = LevelHandler.ConvertIDToLeveData(ItemID - HuffleCrestOffset);
                LevelHandler.UnlockHufflepuffCrest(level);
                break;
            case < 699: // Handle True Wizards
                level = LevelHandler.ConvertIDToLeveData(ItemID - TrueWizardOffset);
                LevelHandler.UnlockTrueWizard(level);
                break;
            case < 700: // Purple Stud - see APHandler ItemReceived for implementation
                break;
            case < 900: // Handle Gold Brick
                HubHandler.ReceivedGoldBrick(ItemID);
                break;
            case < 935: // Handle Red Brick Collected/Purchasable
                HubHandler.UnlockHubRB(ItemID - RedBrickCollectOffset);
                break;
            case < 975: // Handle Red Brick Purchase
                HubHandler.ReceivedRedBrickUnlock(ItemID - RedBrickPurchOffset);
                break;
            case 1000: // Handle Polyjuice
                break;
            case < 1027: // Handle Spells
                SpellHandler.UnlockSpell(ItemID - SpellPurchOffset, Mod.GameInstance!.CurrentP1CharID, Mod.GameInstance!.CurrentP2CharID);
                break;
            case >= CharacterHandler.DLCCharacterOffset and < CharacterHandler.DLCCharacterOffset + 10:
                CharacterHandler.UnlockDLCCharacter(ItemID);
                break;
            default:
                Helper.PrintToLog($"Unknown item received: {ItemID}");
                break;
        }
    }

    /* 
    Dark Times is level 0, Hub is levels 1-4. This is a helper function to conver level ID to AP ID.
    upon check completion. The final status screens are considered part of leaky cauldron map ID so 
    if Map ID is 1-4, we evaluate the previous level ID instead of the current one.
    */
    public static int? GetApID(int level, int prevLevel)
    {
        return level switch
        {
            > 4 => level - 4,
            0 => level,
            > 0 and < 5 when prevLevel == 0 => prevLevel,
            > 0 and < 5 when prevLevel > 4 => prevLevel - 4,
            _ => null
        };
    }

    // Reverse wrappers for our hooks
    public static List<IAsmHook> _asmHooks = [];
    private static IReverseWrapper<LevelComplete> _reverseWrapOnLevelComplete = default!;
    private static IReverseWrapper<LevelSIPComplete> _reverseWrapOnLevelSIP = default!;
    private static IReverseWrapper<TrueWizardComplete> _reverseWrapOnTrueWizard = default!;
    private static IReverseWrapper<CrestsComplete> _reverseWrapOnCrests = default!;
    private static IReverseWrapper<RedBrickPurchase> _reverseWrapOnRedBrickPurch = default!;
    private static IReverseWrapper<GoldBrickPurchase> _reverseWrapOnGoldBrickPurch = default!;
    private static IReverseWrapper<SpellUnlock> _reverseWrapOnSpellUnlock = default!;
    private static IReverseWrapper<HubCharacterCollected> _reverseWrapOnHubCharacterCollected = default!;
    private static IReverseWrapper<LevelCharacterCollected> _reverseWrapOnLevelCharacterCollected = default!;
    private static IReverseWrapper<CharacterPurchased> _reverseWrapOnCharacterPurchased = default!;
    private static IReverseWrapper<HubSIP> _reverseWrapOnHubSIP = default!;
    private static IReverseWrapper<HubGB> _reverseWrapOnHubGB = default!;
    private static IReverseWrapper<HubRB> _reverseWrapOnHubRB = default!;
    private static IReverseWrapper<HubMapEntry> _reverseWrapOnHubMapEntry = default!;
    private static IReverseWrapper<HubGhostPath> _reverseWrapOnHubGhostPath = default!;
    private static IReverseWrapper<UpdateLevel> _reverseWrapOnLevelUpdate = default!;
    private static IReverseWrapper<UpdateMap> _reverseWrapOnMapUpdate = default!;
    private static IReverseWrapper<OpenCloseShop> _reverseWrapOnShopUpdate = default!;
    private static IReverseWrapper<OpenMenu> _reverseWrapOnOpenMenu = default!;
    private static IReverseWrapper<ReduceMenuCount> _reverseWrapOnReduceMenuCount = default!;
    private static IReverseWrapper<CloseMenu> _reverseWrapOnCloseMenu = default!;
    private static IReverseWrapper<CharacterCmp> _reverseWrapOnCharacterCmp = default!;
    private static IReverseWrapper<OpenPolyjuicePot> _reverseWrapOnOpenPolyjuicePot = default!;
    private static IReverseWrapper<ClosePolyjuicePot> _reverseWrapOnClosePolyjuicePot = default!;
    private static IReverseWrapper<ChangeCharacters> _reverseWrapOnChangeCharacters = default!;
    private static IReverseWrapper<ChangeYears> _reverseWrapChangeYears = default!;
    private static IReverseWrapper<HandleInterruptedMessage> _reverseWrapOnHandleInterruptedMessage = default!;
    private static IReverseWrapper<CheckSpecsUnlock> _reverseWrapOnCheckSpecsUnlock = default!;
    private static IReverseWrapper<CheckHermBagUnlock> _reverseWrapHermBagUnlock = default!;
    private static IReverseWrapper<CheckPolyjuiceUnlock> _reverseWrapOnCheckPolyjuiceUnlock = default!;
    private static IReverseWrapper<SetDuelingHealth> _reverseWrapOnSetDuelingHealth = default!;
    private static IReverseWrapper<ShopItemSelected> _reverseWrapOnShopItemSelected = default!;
    private static IReverseWrapper<CharacterShopItemSelected> _reverseWrapOnCharacterShopItemSelected = default!;
    private static IReverseWrapper<SendPlayerDeath> _reverseWrapOnSendPlayerDeath = default!;
    private static IReverseWrapper<SendPlayerKnockback> _reverseWrapOnSendPlayerKnockback = default!;
    private static IReverseWrapper<StudCollected> _reverseWrapOnStudCollected = default!;
    private static IReverseWrapper<CheckCutsceneMap> _reverseWrapOnCheckCutsceneMap = default!; // used to skip the 3 brothers

    // Modifying the associated assembly of our game to call our functions
    // TODO: Future proof this from game updates by implementing signature scanning
    public void SetupHooks(IReloadedHooks hooks)
    {
        if (GameVersion.Is64)
        {
            Helper.PrintToLog("Installing the 64-bit hooks (LEGO Harry Potter Collection).");
            HooksX64.SetupHooks(hooks);
            return;
        }

        string[] completeLevelHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnLevelComplete, out _reverseWrapOnLevelComplete)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(completeLevelHook, (long)(Mod.BaseAddress + 0x4B80CB), AsmHookBehaviour.ExecuteAfter).Activate());

        string[] completeLevelSIPHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnLevelSIP, out _reverseWrapOnLevelSIP)}",
            "popad",
            "popfd",

        };
        _asmHooks.Add(hooks.CreateAsmHook(completeLevelSIPHook, (long)(Mod.BaseAddress + 0x313967), AsmHookBehaviour.ExecuteAfter).Activate());

        string[] completeTrueWizardHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnTrueWizard, out _reverseWrapOnTrueWizard)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(completeTrueWizardHook, (long)(Mod.BaseAddress + 0x5B2A83), AsmHookBehaviour.ExecuteAfter).Activate());

        string[] completeHogwartsCrestHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnHouseCrest, out _reverseWrapOnCrests)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(completeHogwartsCrestHook, (long)(Mod.BaseAddress + 0x16C0A), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] purchaseRedBrickHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnRedBrickPurchase, out _reverseWrapOnRedBrickPurch)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(purchaseRedBrickHook, (long)(Mod.BaseAddress + 0x8928), AsmHookBehaviour.ExecuteAfter).Activate());

        string[] purchaseGoldBrickHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnGoldBrickPurchase, out _reverseWrapOnGoldBrickPurch)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(purchaseGoldBrickHook, (long)(Mod.BaseAddress + 0x9039), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] spellUnlockHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnSpellUnlock, out _reverseWrapOnSpellUnlock)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(spellUnlockHook, (long)(Mod.BaseAddress + 0x33358B), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] hubCharacterCollectedHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnHubCharacterCollected, out _reverseWrapOnHubCharacterCollected)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(hubCharacterCollectedHook, (long)(Mod.BaseAddress + 0x42F6E), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] levelCharacterCollectedHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnLevelCharacterCollected, out _reverseWrapOnLevelCharacterCollected)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(levelCharacterCollectedHook, (long)(Mod.BaseAddress + 0x42FD7), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] characterPurchasedHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnCharacterPurchased, out _reverseWrapOnCharacterPurchased)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(characterPurchasedHook, (long)(Mod.BaseAddress + 0x418968), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] rescueHubSIPHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnHubSIP, out _reverseWrapOnHubSIP)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(rescueHubSIPHook, (long)(Mod.BaseAddress + 0x313BF1), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] collectHubGBHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnHubGB, out _reverseWrapOnHubGB)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(collectHubGBHook, (long)(Mod.BaseAddress + 0x3137EF), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] collectHubRBHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnHubRB, out _reverseWrapOnHubRB)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(collectHubRBHook, (long)(Mod.BaseAddress + 0x71E92), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] HubMapEntryHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnHubMapEntry, out _reverseWrapOnHubMapEntry)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(HubMapEntryHook, (int)(Mod.BaseAddress + 0x38066C), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] handleHubGhostPathUpdatesHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnHubGhostPath, out _reverseWrapOnHubGhostPath)}",
            "popad",
            "popfd",
            "test esi, esi", // Stolen with the OR, the jnz needs it
        };
        _asmHooks.Add(hooks.CreateAsmHook(handleHubGhostPathUpdatesHook, (long)(Mod.BaseAddress + 0x37CE63), AsmHookBehaviour.DoNotExecuteOriginal).Activate());

        string[] updateLevelHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnLevelChange, out _reverseWrapOnLevelUpdate)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(updateLevelHook, (long)(Mod.BaseAddress + 0x35641B), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] updateMapIDHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnMapUpdate, out _reverseWrapOnMapUpdate)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(updateMapIDHook, (long)(Mod.BaseAddress + 0x356424), AsmHookBehaviour.ExecuteAfter).Activate());

        string[] openCloseShopHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnShopChange, out _reverseWrapOnShopUpdate)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(openCloseShopHook, (long)(Mod.BaseAddress + 0x417074), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] openMenuHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnOpenMenu, out _reverseWrapOnOpenMenu)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(openMenuHook, (long)(Mod.BaseAddress + 0x212145), AsmHookBehaviour.ExecuteFirst).Activate());

        // The game's vanilla behavior is to check if the character is purchased before allowing the player to switch to them in freeplay.
        // This hook adjusts that behavior so it doesn't check in levels, but does check in hub.
        string[] characterCmpHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnCharacterCmp, out _reverseWrapOnCharacterCmp)}",
            "test al, al",
            "jnz skip_cmp", 

            // ---- RUN CMP PATH (original logic) ----
            "popad",
            "popfd",
            "cmp byte [eax + esi + 0x74], 0",
            "je bail",

            // Original success path: mov eax,1 ; jmp 418931
            "mov eax, 1",
            hooks.Utilities.GetAbsoluteJumpMnemonics((nint)Mod.BaseAddress + 0x418931, false),


            // ---- SKIP CMP PATH (pretend CMP passed) ----
            "skip_cmp:",
            "popad",
            "popfd",
            hooks.Utilities.GetAbsoluteJumpMnemonics((nint)Mod.BaseAddress + 0x418931, false),

            // ---- BAIL LABEL (failure path → 41891A) ----
            "bail:",
            hooks.Utilities.GetAbsoluteJumpMnemonics((nint)Mod.BaseAddress + 0x41891A, false),
        };
        _asmHooks.Add(hooks.CreateAsmHook(characterCmpHook, (long)(Mod.BaseAddress + 0x41890C), AsmHookBehaviour.DoNotExecuteOriginal).Activate());

        string[] reduceMenuCountHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnReduceMenuCount, out _reverseWrapOnReduceMenuCount)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(reduceMenuCountHook, (long)(Mod.BaseAddress + 0x212244), AsmHookBehaviour.ExecuteAfter).Activate());

        string[] closeMenuHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnCloseMenu, out _reverseWrapOnCloseMenu)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(closeMenuHook, (long)(Mod.BaseAddress + 0x218347), AsmHookBehaviour.ExecuteAfter).Activate());

        string[] openPolyjuicePotHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnOpenPolyjuicePot, out _reverseWrapOnOpenPolyjuicePot)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(openPolyjuicePotHook, (long)(Mod.BaseAddress + 0x55156A), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] closePolyjuicePotHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnClosePolyjuicePot, out _reverseWrapOnClosePolyjuicePot)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(closePolyjuicePotHook, (long)(Mod.BaseAddress + 0x552DE0), AsmHookBehaviour.ExecuteFirst).Activate());

        // Handles Spell logic when you change charactesr
        string[] changeCharactersHook =
        {
            "use32",
            "push edx",
            "push edi",
            "mov edx, ebp",
            "mov edi, esi",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnChangeCharacters, out _reverseWrapOnChangeCharacters)}",
            "popad",
            "popfd",
            "pop edi",
            "pop edx",
        };
        _asmHooks.Add(hooks.CreateAsmHook(changeCharactersHook, (long)(Mod.BaseAddress + 0x5440EC), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] changeYearsHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnChangeYears, out _reverseWrapChangeYears)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(changeYearsHook, (long)(Mod.BaseAddress + 0x3A55F2), AsmHookBehaviour.ExecuteAfter).Activate());

        string[] handleInterruptedMessageHook =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnHandleInterruptedMessage, out _reverseWrapOnHandleInterruptedMessage)}",
            "popad",
            "popfd",
        };
        // Normal Zero Out Hint Game Code
        _asmHooks.Add(hooks.CreateAsmHook(handleInterruptedMessageHook, (long)(Mod.BaseAddress + 0x3C77E7), AsmHookBehaviour.ExecuteFirst).Activate());
        // Walking through Loading Zone Zero Out Hint Game Code
        _asmHooks.Add(hooks.CreateAsmHook(handleInterruptedMessageHook, (long)(Mod.BaseAddress + 0x3C727B), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] checkSpecsUnlockHook =
        {
            // Push and Pop all Registers except for the ECX register since we need it in our function
            "use32",
            "pushfd",
            "push eax",
            "push ebx",
            "push edx",
            "push esi",
            "push edi",
            "push ebp",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnCheckSpecsUnlock, out _reverseWrapOnCheckSpecsUnlock)}",
            "pop ebp",
            "pop edi",
            "pop esi",
            "pop edx",
            "pop ebx",
            "pop eax",
            "popfd",
        };
        // Specs Animation 1
        _asmHooks.Add(hooks.CreateAsmHook(checkSpecsUnlockHook, (long)(Mod.BaseAddress + 0x3EEE0), AsmHookBehaviour.DoNotExecuteOriginal).Activate());
        // Specs Animation 2
        _asmHooks.Add(hooks.CreateAsmHook(checkSpecsUnlockHook, (long)(Mod.BaseAddress + 0x3EF80), AsmHookBehaviour.DoNotExecuteOriginal).Activate());
        // If Specs is usable of not
        _asmHooks.Add(hooks.CreateAsmHook(checkSpecsUnlockHook, (long)(Mod.BaseAddress + 0x6C4AB), AsmHookBehaviour.DoNotExecuteOriginal).Activate());

        string[] checkHermBagUnlockHook =
        {
            // Push and Pop all Registers except for the ECX register since we need it in our function
            "use32",
            "pushfd",
            "push eax",
            "push ebx",
            "push edx",
            "push esi",
            "push edi",
            "push ebp",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnCheckHermBagUnlock, out _reverseWrapHermBagUnlock)}",
            "pop ebp",
            "pop edi",
            "pop esi",
            "pop edx",
            "pop ebx",
            "pop eax",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(checkHermBagUnlockHook, (long)(Mod.BaseAddress + 0x41FB2), AsmHookBehaviour.ExecuteAfter).Activate());

        string[] checkPolyjuiceUnlockHook =
        {
            "use32",
            "pushfd",
            "push ebx",
            "push ecx",
            "push edx",
            "push esi",
            "push edi",
            "push ebp",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnCheckPolyjuiceUnlock, out _reverseWrapOnCheckPolyjuiceUnlock)}",
            "pop ebp",
            "pop edi",
            "pop esi",
            "pop edx",
            "pop ecx",
            "pop ebx",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(checkPolyjuiceUnlockHook, (long)(Mod.BaseAddress + 0x1BCC3), AsmHookBehaviour.ExecuteAfter).Activate());

        string[] startDuelHook =
        {
            // Push and Pop all Registers except for the ECX register since we need it in our function
            "use32",
            "pushfd",
            "push eax",
            "push ebx",
            "push edx",
            "push esi",
            "push edi",
            "push ebp",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnSetDuelingHealth, out _reverseWrapOnSetDuelingHealth)}",
            "pop ebp",
            "pop edi",
            "pop esi",
            "pop edx",
            "pop ebx",
            "pop eax",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(startDuelHook, (long)(Mod.BaseAddress + 0x8C75E), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] shopItemSelected =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnShopItemSelected, out _reverseWrapOnShopItemSelected)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(shopItemSelected, (long)(Mod.BaseAddress + 0x792C3), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] characterShopItemSelected =
        {
            "use32",
            "push ebx",
            "mov ebx, esi",
            "push eax",
            "push ecx",
            "push edx",
            "push ebp",
            "push edi",
            "pushfd",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnCharacterShopItemSelected, out _reverseWrapOnCharacterShopItemSelected)}",
            "popfd",
            "pop edi",
            "pop ebp",
            "pop edx",
            "pop ecx",
            "pop eax",
            "pop ebx",
        };
        _asmHooks.Add(hooks.CreateAsmHook(characterShopItemSelected, (long)(Mod.BaseAddress + 0x88C0B), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] sendDeath =
        {
            "use32",
            "pushfd",
            "pushad",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnSendPlayerDeath, out _reverseWrapOnSendPlayerDeath)}",
            "popad",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(sendDeath, (int)(Mod.BaseAddress + 0x3F8E6D), AsmHookBehaviour.ExecuteAfter).Activate());

        string[] sendKnockback =
        {
            "use32",
            "push ebx",
            "mov ebx, esi",
            "push eax",
            "push ecx",
            "push edx",
            "push ebp",
            "push edi",
            "pushfd",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnSendPlayerKnockback, out _reverseWrapOnSendPlayerKnockback)}",
            "popfd",
            "pop edi",
            "pop ebp",
            "pop edx",
            "pop ecx",
            "pop eax",
            "pop ebx",
        };
        _asmHooks.Add(hooks.CreateAsmHook(sendKnockback, (int)(Mod.BaseAddress + 0x3E29F), AsmHookBehaviour.ExecuteAfter).Activate());

        string[] studCollected =
        {
            "use32",
            "push edi",
            "push ecx",
            "mov edi, esi",
            "mov ecx, ebp",
            "push ebx",
            "push eax",
            "push edx",
            "push ebp",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnStudCollected, out _reverseWrapOnStudCollected)}",
            "pop ebp",
            "pop edx",
            "pop eax",
            "pop ebx",
            "pop ecx",
            "pop edi"
        };
        _asmHooks.Add(hooks.CreateAsmHook(studCollected, (long)(Mod.BaseAddress + 0x3B0AEC), AsmHookBehaviour.ExecuteFirst).Activate());

        string[] checkCutsceneMapHook =
        {
            // Push and Pop all Registers except for the EAX register since we need it in our function
            "use32",
            "pushfd",
            "push ebx",
            "push ecx",
            "push edx",
            "push esi",
            "push edi",
            "push ebp",
            $"{hooks.Utilities.GetAbsoluteCallMnemonics(OnCheckCutsceneMap, out _reverseWrapOnCheckCutsceneMap)}",
            "pop ebp",
            "pop edi",
            "pop esi",
            "pop edx",
            "pop ecx",
            "pop ebx",
            "popfd",
        };
        _asmHooks.Add(hooks.CreateAsmHook(checkCutsceneMapHook, (long)(Mod.BaseAddress + 0x480fA9), AsmHookBehaviour.ExecuteFirst).Activate());

    }

    [Function(CallingConventions.Fastcall)]
    public delegate void LevelComplete();

    internal static void OnLevelComplete()
    {
        int level = Mod.GameInstance!.LevelID;
        int prevLevel = Mod.GameInstance!.PrevLevelID;

        int? apID = GetApID(level, prevLevel);
        if (apID is int id)
        {
            id += levelOffset;
            CheckAndReportLocation(id);
            if (id == 462)
            {
                CheckAndReportLocation(1026); // Apparition is unlocked at the end of 7 Harrys
            }
            CheckWinCon();
            if (Mod.LHP2_AP!.SlotDataInstance!.EndGoal == 0)
                LevelHandler.CheckEndOfLevelHint(id);
        }

    }

    [Function(CallingConventions.Fastcall)]
    public delegate void LevelSIPComplete();
    internal static void OnLevelSIP()
    {
        int level = Mod.GameInstance!.LevelID;

        int? apID = GetApID(level, 0); // SIP shouldn't need prev level so just pass 0
        if (apID is int id)
            CheckAndReportLocation(id + SIPOffset);
    }

    [Function(CallingConventions.Fastcall)]
    public delegate void TrueWizardComplete();
    internal static void OnTrueWizard()
    {
        int level = Mod.GameInstance!.LevelID;

        int? apID = GetApID(level, 0); // True Wizard shouldn't need prev level so just pass 0
        if (apID is int id)
            CheckAndReportLocation(id + TrueWizardOffset);
    }

    [Function([FunctionAttribute.Register.eax],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void CrestsComplete(int value);
    internal static void OnHouseCrest(int value)
    {
        int level = Mod.GameInstance!.LevelID;
        int? apID = GetApID(level, 0); // Crests shouldn't need prev level so just pass 0
        if (apID is int id)
        {
            switch (value)
            {
                case 0x21C:
                    CheckAndReportLocation(id + GryfCrestOffset);
                    break;
                case 0x21E:
                    CheckAndReportLocation(id + SlythCrestOffset);
                    break;
                case 0x220:
                    CheckAndReportLocation(id + RavenCrestOffset);
                    break;
                case 0x222:
                    CheckAndReportLocation(id + HuffleCrestOffset);
                    break;
                default:
                    Helper.PrintToLog($"Unknown Crest Completed value: {value}. Please report to the devs.");
                    break;
            }
        }
    }

    [Function([FunctionAttribute.Register.ecx],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void RedBrickPurchase(int ecx);
    internal static void OnRedBrickPurchase(int ecx)
    {
        if (Mod.LHP2_AP!.SlotDataInstance!.ShuffleRedBricks == 1)
        {
            Helper.PrintToLog("Red Brick Purchase detected but red brick purchases aren't shuffled, ignoring.");
            return;
        }
        CheckAndReportLocation(ecx + RedBrickPurchOffset);
    }

    [Function([FunctionAttribute.Register.ebx],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void GoldBrickPurchase(int ebx);
    internal static void OnGoldBrickPurchase(int ebx)
    {
        if (Mod.LHP2_AP!.SlotDataInstance!.ShuffleGoldBrickPurchases < 1)
        {
            Helper.PrintToLog("Gold Brick Purchase detected but gold brick purchases aren't shuffled, ignoring.");
            return;
        }
        int itemId = BitOperations.TrailingZeroCount(ebx);
        CheckAndReportLocation(itemId + GoldBrickPurchOffset);

    }

    [Function([FunctionAttribute.Register.eax, FunctionAttribute.Register.edx],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void SpellUnlock(int eax, int edx);
    internal static void OnSpellUnlock(int eax, int edx)
    {
        // Only run if in Joke Shop or in 7 Harrys Delum/Bag lesson
        int mapID;
        lock (Mod.GameInstance!.MapLock)
        {
            mapID = Mod.GameInstance!.MapID;
        }
        if (mapID == 369 || mapID == 375
            || mapID == 383 || mapID == 387 || mapID == 166)
        {
            Helper.PrintToLog($"Spell Unlock Function Ran: EDX is 0x{edx:X} and EAX is 0x{eax:X}");

            if (edx == 0x80000) // Handles Herm Bag Unlock
            {
                CheckAndReportLocation(1025);
                return;
            }

            int itemId = BitOperations.TrailingZeroCount(eax);
            itemId += SpellPurchOffset;

            if (itemId <= 975 || (itemId > 994 && itemId != 1001)) // 1001 is to handle Delum Lesson, rest are joke spells
            {
                return; // Ignore non purchased spells that are unlocked
            }

            if (itemId < 995 && Mod.LHP2_AP!.SlotDataInstance!.ShuffleJokeSpells < 1)
            {
                return; // Ignore joke spells if they aren't shuffled
            }
            CheckAndReportLocation(itemId);
        }

    }

    [Function([FunctionAttribute.Register.eax, FunctionAttribute.Register.edx],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void HubCharacterCollected(IntPtr eax, int edx);
    internal static void OnHubCharacterCollected(IntPtr eax, int edx)
    {
        int mapID;
        lock (Mod.GameInstance!.MapLock)
        {
            mapID = Mod.GameInstance!.MapID;
        }
        if (Mod.LHP2_AP!.SlotDataInstance!.ShuffleCharacterTokens == 2)
        {
            Helper.PrintToLog($"Hub Character Token Collected but not shuffled. EAX: 0x{eax:X}, EDX: 0x{edx:X}, Map ID: {mapID}");
            return;
        }
        int itemID = CharacterHandler.GetHubTokenItemID(eax, edx);
        if (itemID == -1)
        {
            Helper.PrintToLog("Error getting Level Token Item ID");
            Helper.PrintToLog($"EAX is: 0x{eax:X}");
            Helper.PrintToLog($"EDX is: 0x{edx:X}");
            Helper.PrintToLog("Map ID is: " + mapID);
            return;
        }
        if (CharacterHandler.IsDLCCharacter(itemID))
        {
            return; // Collection DLC characters have no token location
        }
        CheckAndReportLocation(itemID + tokenOffset);
    }

    [Function([FunctionAttribute.Register.ebx],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void LevelCharacterCollected(int ebx);
    internal static void OnLevelCharacterCollected(int ebx)
    {
        int mapID;
        lock (Mod.GameInstance!.MapLock)
        {
            mapID = Mod.GameInstance!.MapID;
        }
        int itemID = CharacterHandler.GetLevelTokenItemID(ebx);
        if (Mod.LHP2_AP!.SlotDataInstance!.ShuffleCharacterTokens == 2)
        {
            Helper.PrintToLog($"Level Character Token Collected but not shuffled. Map ID: {mapID}");
            CharacterHandler.UnlockToken(itemID); // Unlock the token so the player can continue to progress even if they can't save and exit a level.
            return;
        }
        if (itemID == -1)
        {
            Helper.PrintToLog("Error getting Level Token Item ID");
            Helper.PrintToLog($"EBX is: 0x{ebx:X}");
            Helper.PrintToLog("Map ID is: " + mapID);
            return;
        }
        if (CharacterHandler.IsDLCCharacter(itemID))
        {
            return; // Collection DLC characters have no token location
        }
        CheckAndReportLocation(itemID + tokenOffset);
    }

    [Function([FunctionAttribute.Register.eax, FunctionAttribute.Register.ecx],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void CharacterPurchased(IntPtr ecx, int eax);
    internal static void OnCharacterPurchased(IntPtr ecx, int eax)
    {
        bool prevInShop;
        int mapID;
        lock (Mod.GameInstance!.StateLock)
        {
            prevInShop = Mod.GameInstance!.PrevInShop;
        }
        lock (Mod.GameInstance!.MapLock)
        {
            mapID = Mod.GameInstance!.MapID;
        }
        if (MadamMalkinMapIDs.Contains(mapID) && prevInShop == true) //Make sure Player is in Robe Shop
        {
            if (Mod.LHP2_AP!.SlotDataInstance!.ShuffleCharacterTokens == 1)
            {
                Helper.PrintToLog("Character Purchase detected but character purchases aren't shuffled, ignoring.");
                return;
            }
            int itemID = CharacterHandler.GetPurchaseCharacterID(ecx, eax);
            if (itemID == -1)
            {
                Helper.PrintToLog("Error getting Purchased Character ID");
                Helper.PrintToLog($"EAX is: {eax:X}");
                Helper.PrintToLog($"ECX is: {ecx:X}");
                Helper.PrintToLog("Map ID is: " + mapID);
                return;
            }
            CheckAndReportLocation(itemID);
        }
    }

    [Function([FunctionAttribute.Register.edx],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void HubSIP(int edx);
    internal static void OnHubSIP(int edx)
    {
        int itemID = HubHandler.GetHubID(edx);
        if (itemID == -1)
        {
            Helper.PrintToLog("Error getting SIP ID from Hub");
            Helper.PrintToLog($"EDX is: 0x {edx:X}");
            int lookupvalue = edx * 4 + 2;
            Helper.PrintToLog($"Lookup Value should be: 0x{lookupvalue:X}");
            int mapID;
            lock (Mod.GameInstance!.MapLock)
            {
                mapID = Mod.GameInstance!.MapID;
            }
            Helper.PrintToLog("Map ID is: " + mapID);
            return;
        }
        CheckAndReportLocation(itemID + HubSIPOffset);

    }

    [Function([FunctionAttribute.Register.eax],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void HubGB(int eax);
    internal static void OnHubGB(int eax)
    {
        int itemID = HubHandler.GetHubID(eax);
        if (itemID == -1)
        {
            Helper.PrintToLog("Error getting GB ID from Hub");
            Helper.PrintToLog($"EAX is: 0x{eax:X}");
            int lookupvalue = eax * 4 + 2;
            Helper.PrintToLog($"Lookup Value should be: 0x{lookupvalue:X}");
            int mapID;
            lock (Mod.GameInstance!.MapLock)
            {
                mapID = Mod.GameInstance!.MapID;
            }
            Helper.PrintToLog("Map ID is: " + mapID);
            return;
        }
        CheckAndReportLocation(itemID + HubGBOffset);

    }

    [Function([FunctionAttribute.Register.eax],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void HubRB(int eax);
    internal static void OnHubRB(int eax)
    {
        int mapID;
        lock (Mod.GameInstance!.MapLock)
        {
            mapID = Mod.GameInstance!.MapID;
        }
        if (Mod.LHP2_AP!.SlotDataInstance!.ShuffleRedBricks == 2)
        {
            Helper.PrintToLog($"Hub RB Collected but not shuffled. Map ID: {mapID}");
            return;
        }

        int itemID = HubHandler.GetHubID(eax);
        if (itemID == -1)
        {
            Helper.PrintToLog("Error getting RB ID from Hub");
            Helper.PrintToLog($"EAX is: 0x{eax:X}");
            int lookupvalue = eax * 4 + 2;
            Helper.PrintToLog($"Lookup Value should be: 0x{lookupvalue:X}");
            Helper.PrintToLog("Map ID is: " + mapID);
            return;
        }
        CheckAndReportLocation(itemID + RedBrickCollectOffset);

    }

    [Function([FunctionAttribute.Register.eax],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void HubMapEntry(int eax);
    internal static void OnHubMapEntry(int eax)
    {
        if (eax == 0x184) // Offset for Y5Diagon which is where the player first loads into
        {
            HubHandler.WriteInitialHubSaveFlags();
        }
    }

    [Function([FunctionAttribute.Register.eax, FunctionAttribute.Register.edx],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void HubGhostPath(int eax, int edx);
    private static void OnHubGhostPath(int eax, int edx)
    {
        HubHandler.HandleGhostPaths(eax, edx); // the 64-bit hook passes a nint
    }

    [Function([FunctionAttribute.Register.eax],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void UpdateLevel(int value);
    internal static unsafe void OnLevelChange(int value)
    {
        if (Mod.GameInstance!.LevelID == value)
        {
            Helper.PrintToLog($"Level ID stayed the same, no update. Level ID: {value}");
            return;
        }
        Mod.GameInstance!.PrevLevelID = Mod.GameInstance!.LevelID;
        Mod.GameInstance!.LevelID = value;
        Helper.PrintToLog($"Level ID updated to {value}.");
        if (value is >= 1 and <= 4)
        {
            HubHandler.ChangeLeakyLoadingZones(value);
            HubHandler.UpdateMissingMapConstants(value);
        }
        if (value >= 1 && value <= 4 && (Mod.GameInstance!.PrevLevelID == 0 || Mod.GameInstance!.PrevLevelID > 4))
        {
            // Clear out the studs to write to the total so that we don't duplicate stud count
            // ulong* studTotalAddress = *(ulong**)(Mod.BaseAddress + 0xC5B600);
            // ulong* inLevelP1StudAddress = (ulong*)(Mod.BaseAddress + 0xC53E88);
            // ulong* inLevelP2StudAddress = (ulong*)(Mod.BaseAddress + 0xC53EA0);
            ulong* p1StudValueToWriteAddress = (ulong*)Addr.StudValueToWriteP1;
            ulong* p2StudValueToWriteAddress = (ulong*)Addr.StudValueToWriteP2;
            // *studTotalAddress += *inLevelP1StudAddress + *inLevelP2StudAddress;
            // *inLevelP1StudAddress = 0;
            // *inLevelP2StudAddress = 0;
            *p1StudValueToWriteAddress = 0;
            *p2StudValueToWriteAddress = 0;
        }
        if (value is < 1 or > 4)
        {
            CharacterHandler.RemoveExtraFreeplayChars(value);
        }
    }

    [Function([FunctionAttribute.Register.ecx],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void UpdateMap(int value);
    internal static unsafe void OnMapUpdate(int value)
    {
        int mapID = value;
        int prevMapID;
        lock (Mod.GameInstance!.MapLock)
        {
            prevMapID = Mod.GameInstance!.MapID; // using map ID here cause it is before the update
        }
        if (mapID == prevMapID && Mod.GameInstance!.LevelID <= 4 && Mod.GameInstance!.LevelID >= 1)
        {
            HintSystem.AddInterruptedMessageToFront("This map isn't available in this year. Please time travel to access", 0);
        }
        lock (Mod.GameInstance!.MapLock)
        {
            Mod.GameInstance!.PrevMapID = Mod.GameInstance!.MapID;
            Mod.GameInstance!.MapID = value;
            Mod.GameInstance!.MapID2 = value;
            Mod.GameInstance!.MapID3 = value;
            prevMapID = Mod.GameInstance!.PrevMapID;
        }

        // When leaving Leaky & staying in Hub, we want to verify what the London ID is still correct
        if (LeakyMapIDs.Contains(prevMapID) && Mod.GameInstance!.LevelID is >= 1 and <= 4)
        {
            // HubHandler.VerifyLondonMapIDs();
            HubHandler.ChangeLeakyLoadingZones(Mod.GameInstance!.LevelID);
        }

        Helper.PrintToLog($"Map ID updated to {value}.");
        if (value == 402 || prevMapID == 402)
            SpellHandler.ClearCharacterCache();
        bool dlcShop = MadamMalkinMapIDs.Contains(value) && GameVersion.Is64;
        Mod.LHP2_AP!.UpdateDataStorage("map", dlcShop ? DLCShopTrackerMapOffset + value : value);
        ResetItems();
        Mod.LHP2_AP!.UpdateBasedOnLocations(tokenOffset, SpellPurchOffset - 1);
        Mod.LHP2_AP!.UpdateBasedOnItems(SpellPurchOffset, MaxItemID);
        LevelHandler.ImplementMapLogic(value);

        // Load Red Bricks Enabled if Previous map was 402 (menu)
        if (prevMapID == 402)
        {
            HubHandler.LoadRedBricksEnabled();
            HubHandler.RestoreDarkTimesMap();
            HintSystem.RestoreNewGamePtr();
        }

        // Send Polyjuice Potion Check
        if (mapID == 168 && prevMapID == 169)
        {
            CheckAndReportLocation(1000); // Polyjuice Potion is unlocked after drinking it for the first time in story
        }

        // If you enter the level in story and complete it, there have been instances where the individual will time travel. This code makes the game think you are in freeplay upon the final map of the level. We did it on the final map because there were bugs caused (specifical in dark times) where P2 would be a story character that you couldn't control.
        if (FinalLevelMapIDs.Contains(mapID))
        {
            byte* freeplayFlag = (byte*)Addr.FreeplayFlag;
            *freeplayFlag = 1;
        }
    }

    [Function([FunctionAttribute.Register.edx, FunctionAttribute.Register.edi],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void ChangeCharacters(int edx, int edi);

    public static unsafe void OnChangeCharacters(int edx, int edi)
    {
        ushort* initialP1Value = (ushort*)Addr.CharChangeP1;
        ushort* initialP2Value = (ushort*)Addr.CharChangeP2;
        if (*initialP1Value == 0xFFFF)
        {
            Helper.PrintToLog($"P1 Character Changed, Spell Function ran, EDX: {edx:X}");
            Mod.GameInstance!.CurrentP1CharID = edx;
            SpellHandler.ResetSpells();
            Mod.LHP2_AP!.UpdateBasedOnItems(SpellPurchOffset, MaxItemID);
            int currentMapID;
            lock (Mod.GameInstance!.MapLock)
            {
                currentMapID = Mod.GameInstance!.MapID;
            }
            SpellHandler.SpellMapLogic(currentMapID);
            SpellHandler.ResetSpellVisibility(true);
            return;
        }
        if (*initialP2Value == 0xFFFF)
        {
            Helper.PrintToLog($"P2 Character Changed, Spell Function ran, EDX: {edx:X}");
            Mod.GameInstance!.CurrentP2CharID = edx;
            SpellHandler.ResetSpells();
            Mod.LHP2_AP!.UpdateBasedOnItems(SpellPurchOffset, MaxItemID);
            int currentMapID;
            lock (Mod.GameInstance!.MapLock)
            {
                currentMapID = Mod.GameInstance!.MapID;
            }
            SpellHandler.SpellMapLogic(currentMapID);
            SpellHandler.ResetSpellVisibility(false);
            return;
        }
    }

    [Function([FunctionAttribute.Register.eax, FunctionAttribute.Register.esp],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void OpenCloseShop(int eax, int esp);
    internal static void OnShopChange(int eax, int esp)
    {
        bool eaxBit0Set = (eax & 1) != 0;
        int lastNibble = esp & 0xF;
        int ShopMapID;
        lock (Mod.GameInstance!.MapLock)
        {
            ShopMapID = Mod.GameInstance!.MapID;
        }

        if (eaxBit0Set && lastNibble == 0x08)
        {
            lock (Mod.GameInstance!.StateLock)
            {
                Mod.GameInstance!.PrevInLevelSelect = true;
            }
            Helper.PrintToLog("Level Selector Opened");
            ResetItems();
            Mod.LHP2_AP!.UpdateBasedOnItems(0, MaxItemID);
            HubHandler.RestoreLeakyLoadingZones();
        }

        if (eaxBit0Set && lastNibble == 0x0C)
        {
            lock (Mod.GameInstance!.StateLock)
            {
                Mod.GameInstance!.PrevInShop = true;
                Mod.GameInstance!.PrevInShop2 = true;
            }
            Helper.PrintToLog("Shop Opened");
            ResetItems();
            Mod.LHP2_AP!.UpdateBasedOnItems(tokenOffset, levelOffset - 25);
            Mod.LHP2_AP!.UpdateBasedOnLocations(0, tokenOffset - 1);
            // Show DLC purchases as bought too; on the original game they would unlock stand-ins
            if (GameVersion.Is64)
                Mod.LHP2_AP!.UpdateBasedOnLocations(CharacterHandler.DLCCharacterOffset, CharacterHandler.DLCCharacterOffset + 9);
            Mod.LHP2_AP!.UpdateBasedOnItems(RedBrickCollectOffset, RedBrickPurchOffset - 17);
            Mod.LHP2_AP!.UpdateBasedOnLocations(RedBrickPurchOffset, 1026);

            // Joke Shop prices are set when save is loaded. So we handle that by changing it upon opening and closing that shop
            if (JokeShopMapIDs.Contains(ShopMapID) && Mod.LHP2_AP!.SlotDataInstance!.ShuffleJokeSpells == 1)
            {
                Shops.SetJokeShopPrices(Mod.LHP2_AP!.SlotDataInstance!.CheaperShops);
                Shops.UpdateJokeShopPointers();
            }

            if (KnockturnMapIDs.Contains(ShopMapID) && Mod.LHP2_AP!.SlotDataInstance!.ShuffleGoldBrickPurchases == 1)
            {
                Shops.UpdateGoldBrickPointer();
            }

            if (LeakyMapIDs.Contains(ShopMapID) && Mod.LHP2_AP!.SlotDataInstance!.ShuffleRedBricks != 1)
            {
                Shops.UpdateRedBrickPointers();
            }

            if (MadamMalkinMapIDs.Contains(ShopMapID) && Mod.LHP2_AP!.SlotDataInstance!.ShuffleCharacterTokens != 1)
            {
                Shops.UpdateCharacterPointers();
            }
        }
        else
        {
            bool prevInLevelSelect, prevInShop;
            lock (Mod.GameInstance!.StateLock)
            {
                prevInLevelSelect = Mod.GameInstance!.PrevInLevelSelect;
                prevInShop = Mod.GameInstance!.PrevInShop;
            }

            if (!eaxBit0Set && prevInLevelSelect)
            {
                lock (Mod.GameInstance!.StateLock)
                {
                    Mod.GameInstance!.PrevInLevelSelect = false;
                }
                Helper.PrintToLog("Level Selector Closed");

                // Game enters a level before thinking you are out of shop, so if we stay in hub, resetting items/locations here
                if (Mod.GameInstance!.LevelID >= 1 && Mod.GameInstance!.LevelID <= 4)
                {
                    ResetItems();
                    Mod.LHP2_AP!.UpdateBasedOnLocations(tokenOffset, SpellPurchOffset - 1);
                    Mod.LHP2_AP!.UpdateBasedOnItems(SpellPurchOffset, MaxItemID);
                    HubHandler.ChangeLeakyLoadingZones(Mod.GameInstance!.LevelID);
                }
            }
            else if (!eaxBit0Set && prevInShop)
            {
                lock (Mod.GameInstance!.StateLock)
                {
                    Mod.GameInstance!.PrevInShop = false;
                    Mod.GameInstance!.PrevInShop2 = false;
                }
                Helper.PrintToLog("Shop Selector Closed");

                // Game enters a level before thinking you are out of shop, so if we stay in hub, resetting levels here
                if (Mod.GameInstance!.LevelID >= 1 && Mod.GameInstance!.LevelID <= 4)
                {
                    ResetItems();
                    SpellHandler.ResetSpells();
                    Mod.LHP2_AP!.UpdateBasedOnLocations(tokenOffset, SpellPurchOffset - 1);
                    Mod.LHP2_AP!.UpdateBasedOnItems(SpellPurchOffset, MaxItemID);
                }

                // Joke Shop prices are set when save is loaded. So we handle that by changing it upon opening and closing that shop
                if (JokeShopMapIDs.Contains(ShopMapID) && Mod.LHP2_AP!.SlotDataInstance!.ShuffleJokeSpells == 1)
                {
                    Shops.ReverseJokeShopPriceChanges(Mod.LHP2_AP!.SlotDataInstance!.CheaperShops);
                    Shops.ResetJokeShopPointers();
                }

                if (KnockturnMapIDs.Contains(ShopMapID) && Mod.LHP2_AP!.SlotDataInstance!.ShuffleGoldBrickPurchases == 1)
                {
                    Shops.ResetGoldBrickPointer();
                }

                if (LeakyMapIDs.Contains(ShopMapID) && Mod.LHP2_AP!.SlotDataInstance!.ShuffleRedBricks != 1)
                {
                    Shops.ResetRedBrickPointers();
                }

                if (MadamMalkinMapIDs.Contains(ShopMapID) && Mod.LHP2_AP!.SlotDataInstance!.ShuffleCharacterTokens != 1)
                {
                    Shops.ResetCharacterPointers();
                }
            }
        }
    }

    // Picking up a collectable in hub triggers menu code too. edi was always 2 when pausing and EBP was always 6 when pausing.
    [Function([FunctionAttribute.Register.edi],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void OpenMenu(int edi);
    internal static unsafe void OnOpenMenu(int edi)
    {
        if (edi != 2)
        {
            return;
        }

        // Take into account that menu opens when selecting freeplay/story.
        bool prevInShop;
        lock (Mod.GameInstance!.StateLock)
        {
            prevInShop = Mod.GameInstance!.PrevInShop;
        }

        if (prevInShop == true)
        {
            return;
        }

        // Quality of life update so that players can more quickly change years
        byte* menuCheatAddress = (byte*)Addr.CheatInput;
        byte[] bytes = [24, 31, 11, 14, 13, 3]; // Y5LOND
        for (int i = 0; i < 6; i++)
        {
            Memory.Instance.Write((nuint)(menuCheatAddress + i), bytes[i]);
        }

        // If in level, want to sync to locations except for Red bricks & Spells
        if (Mod.GameInstance!.LevelID < 1 || Mod.GameInstance!.LevelID > 4)
        {
            Helper.PrintToLog("Menu Opened");
            lock (Mod.GameInstance!.StateLock)
            {
                Mod.GameInstance!.PrevInMenu = true;
            }
            ResetItems();
            Mod.LHP2_AP!.UpdateBasedOnLocations(0, RedBrickPurchOffset - 1);
            Mod.LHP2_AP!.UpdateBasedOnItems(RedBrickPurchOffset, MaxItemID);
            HintSystem.UpdateWinConText();

            if (Mod.GameInstance!.LevelID == 16)
            {
                HubHandler.FixReturnToLeakyCauldron();
            }

            if (Mod.GameInstance!.LevelID == 27) // Flaw in the Plan
            {
                if (Mod.LHP2_AP!.SlotDataInstance!.EndGoal == 0)
                {
                    LevelHandler.LockLevel(LevelHandler.LevelData.TheFlawInThePlan);
                }
            }
        }
        else // In Hub, want to show all items
        {
            Helper.PrintToLog("Menu Opened");
            lock (Mod.GameInstance!.StateLock)
            {
                Mod.GameInstance!.PrevInMenu = true;
            }
            ResetItems();
            Mod.LHP2_AP!.UpdateBasedOnItems(0, MaxItemID);
            HubHandler.UpdateGoldBrickCount();
            HintSystem.UpdateWinConText();
            SpellHandler.UnlockAllPassiveSpells();
        }
    }

    [Function([], FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate bool CharacterCmp();

    internal static bool OnCharacterCmp()
    {
        // Only run CMP on menu map or levels 1–4
        lock (Mod.GameInstance!.MapLock)
        {
            if (Mod.GameInstance!.MapID == 402)
                return false;
        }

        if (Mod.GameInstance!.LevelID >= 1 && Mod.GameInstance!.LevelID <= 4)
            return false;

        return true;   // skip CMP everywhere else
    }

    [Function([FunctionAttribute.Register.edi],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void ReduceMenuCount(int edi);
    internal static void OnReduceMenuCount(int edi)
    {
        bool prevInMenu;
        int MapID;
        lock (Mod.GameInstance!.StateLock)
        {
            prevInMenu = Mod.GameInstance!.PrevInMenu;
        }
        lock (Mod.GameInstance!.MapLock)
        {
            MapID = Mod.GameInstance!.MapID;
        }
        if (!prevInMenu || MapID == 402 || edi != 1) // Only trigger when in menu, not on main menu, and when menu level goes back to 1
        {
            return;
        }
        Helper.PrintToLog($"Reduce Menu Count Triggered. PrevInMenu: {prevInMenu}, MapID: {MapID}, EDI: {edi}");
        HubHandler.SaveRedBricksEnabled();
    }

    [Function(CallingConventions.Fastcall)]
    public delegate void CloseMenu();
    internal static void OnCloseMenu()
    {
        // Take into account that this code runs multiple times.
        bool prevInMenu;
        lock (Mod.GameInstance!.StateLock)
        {
            prevInMenu = Mod.GameInstance!.PrevInMenu;
        }

        if (!prevInMenu)
        {
            return;
        }

        lock (Mod.GameInstance!.StateLock)
        {
            Mod.GameInstance!.PrevInMenu = false;
        }
        Collection64.FrameMonitor.Restart();
        int mapID;
        lock (Mod.GameInstance!.MapLock)
        {
            mapID = Mod.GameInstance!.MapID;
        }
        Helper.PrintToLog("Menu Closed");
        ResetItems();
        Mod.LHP2_AP!.UpdateBasedOnLocations(tokenOffset, SpellPurchOffset - 1);
        Mod.LHP2_AP!.UpdateBasedOnItems(SpellPurchOffset, MaxItemID);
        HintSystem.RestoreWinConText();
        LevelHandler.ImplementMapLogic(mapID);
        SpellHandler.SpellMapLogic(mapID);
        HubHandler.SaveRedBricksEnabled();
    }

    [Function([FunctionAttribute.Register.eax],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate void OpenPolyjuicePot(uint eax);
    private static void OnOpenPolyjuicePot(uint eax) => HandleOpenPolyjuicePot(eax);

    // player: the character opening the pot (EAX on 32-bit)
    internal static unsafe void HandleOpenPolyjuicePot(nuint player)
    {
        bool prevInLevelSelect;
        lock (Mod.GameInstance!.StateLock)
        {
            prevInLevelSelect = Mod.GameInstance!.PrevInLevelSelect;
        }

        if (prevInLevelSelect == true) // Don't trigger if is in level select
        {
            return;
        }

        byte* eax2 = (byte*)player;
        byte* player1Pointer = *(byte**)Addr.Player1Ptr;

        byte* cauldronBaseAddress = *(byte**)Addr.CauldronPtr;

        if (eax2 == player1Pointer)
        {
            byte* player1CauldronAddress = cauldronBaseAddress + Off.CauldronSelectedItem;
            if (*player1CauldronAddress != 4)
            {
                return; // Only trigger on opening the Polyjuice Pot
            }
            *player1CauldronAddress = 0; // Reset cauldron item selected to 0
            UpdatePolyjuiceOpen();
            return;
        }

        // Only handled if both are known for this version
        if (Addr.CauldronPlayer2Ptr == 0 || Off.CauldronSelectedItemP2 < 0)
        {
            return;
        }

        byte* player2Pointer = *(byte**)Addr.CauldronPlayer2Ptr;

        if (eax2 == player2Pointer)
        {
            byte* player2CauldronAddress = cauldronBaseAddress + Off.CauldronSelectedItemP2;
            if (*player2CauldronAddress != 4)
            {
                return; // Only trigger on opening the Polyjuice Pot
            }
            *player2CauldronAddress = 0;
            UpdatePolyjuiceOpen();
            return;
        }

    }

    private static void UpdatePolyjuiceOpen()
    {
        Helper.PrintToLog("Polyjuice Pot Opened");
        ResetItems();
        Mod.LHP2_AP!.UpdateBasedOnItems(0, tokenOffset - 1);
        Mod.LHP2_AP!.UpdateBasedOnLocations(tokenOffset, SpellPurchOffset - 1);
        Mod.LHP2_AP!.UpdateBasedOnItems(SpellPurchOffset, MaxItemID);
    }

    [Function(CallingConventions.Fastcall)]
    public delegate void ClosePolyjuicePot();
    internal static unsafe void OnClosePolyjuicePot()
    {
        // Pointer read at its real size: an *(int*) would truncate it on 64-bit
        byte* cauldronBaseAddress = *(byte**)Addr.CauldronPtr;
        int cauldronItem = Memory.Instance.Read<int>((nuint)(cauldronBaseAddress + Off.CauldronSelectedItem));
        bool prevInLevelSelect;
        lock (Mod.GameInstance!.StateLock)
        {
            prevInLevelSelect = Mod.GameInstance!.PrevInLevelSelect;
        }
        int mapID;
        lock (Mod.GameInstance!.MapLock)
        {
            mapID = Mod.GameInstance!.MapID;
        }
        if (prevInLevelSelect == true) // Only trigger on opening the Polyjuice Pot
        {
            return;
        }
        Helper.PrintToLog("Polyjuice Pot Closed");
        Memory.Instance.SafeWrite((nuint)(cauldronBaseAddress + Off.CauldronSelectedItem), [0x00]); // Reset cauldron item selected to 0
        ResetItems();
        Mod.LHP2_AP!.UpdateBasedOnLocations(tokenOffset, SpellPurchOffset - 1);
        Mod.LHP2_AP!.UpdateBasedOnItems(SpellPurchOffset, MaxItemID);
        LevelHandler.ImplementMapLogic(mapID);
        SpellHandler.SpellMapLogic(mapID);
    }

    [Function(CallingConventions.Fastcall)]
    public delegate void ChangeYears();
    internal static unsafe void OnChangeYears()
    {
        int mapID;
        lock (Mod.GameInstance!.MapLock)
        {
            mapID = Mod.GameInstance!.MapID;
        }
        byte* menuCheatAddress = (byte*)Addr.CheatInput;
        char[] chars = new char[6];
        for (int i = 0; i < 6; i++)
        {
            int position = Memory.Instance.Read<byte>((nuint)(menuCheatAddress + i));
            if (position >= 0 && position <= 25)
            {
                chars[i] = (char)('A' + position);
            }
            else if (position >= 26 && position <= 35)
            {
                // Maps to 0-9
                chars[i] = (char)('0' + (position - 26));
            }
            else
            {
                chars[i] = '_'; // Unknown character
            }
        }
        string mapString = new(chars);

        // The goal is only sent when the player asks for it, from anywhere
        if (mapString == WinConCode)
        {
            // Held or repeated confirms call this many times: one answer until 2 s of quiet
            long now = Environment.TickCount64;
            bool repeated = now - _lastWinConRequest < 2000;
            _lastWinConRequest = now;
            if (!repeated)
                CheckWinCon(requested: true);
            return;
        }

        // Only run in the hub
        int levelID = Mod.GameInstance!.LevelID;
        if (levelID >= 1 && levelID <= 4)
        {
            Helper.PrintToLog($"Map Requested is: {mapString}");

            if (FastTravelRequests.Contains(mapString))
            {
                HubHandler.FastTravel(mapString);
            }
            else
            {
                Helper.PrintToLog($"Unknown Map Requested: {mapString}.");
            }

        }
        else
        {
            Helper.PrintToLog("Please return to the hub to fast travel.");
            return;
        }
    }

    [Function(CallingConventions.Fastcall)]
    private delegate void HandleInterruptedMessage();
    private static void OnHandleInterruptedMessage()
    {
        HintSystem.HandleInterruptedMessage();
    }

    [Function([],
    FunctionAttribute.Register.ecx, FunctionAttribute.StackCleanup.Callee)]
    private delegate int CheckSpecsUnlock();
    private static int OnCheckSpecsUnlock()
    {
        return SpellHandler.CheckSpecsUnlock();
    }

    [Function([],
    FunctionAttribute.Register.ecx, FunctionAttribute.StackCleanup.Callee)]
    private delegate int CheckHermBagUnlock();
    private static int OnCheckHermBagUnlock()
    {
        return SpellHandler.CheckHermBagUnlock();
    }

    [Function([FunctionAttribute.Register.eax],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate int CheckPolyjuiceUnlock(int eax);
    private static int OnCheckPolyjuiceUnlock(int eax)
    {
        int polyjuiceArray = SpellHandler.CheckPolyjuiceUnlock(eax);
        return polyjuiceArray;
    }

    [Function([FunctionAttribute.Register.ecx],
    FunctionAttribute.Register.ecx, FunctionAttribute.StackCleanup.Callee)]
    public delegate nuint SetDuelingHealth(nuint ecx);

    internal static nuint OnSetDuelingHealth(nuint ecx)
    {
        int mapID;
        lock (Mod.GameInstance!.MapLock)
        {
            mapID = Mod.GameInstance!.MapID;
        }

        if (DuelingMapIDs.Contains(mapID) && Mod.LHP2_AP!.SlotDataInstance!.FasterDuels == 1)
        {
            Helper.PrintToLog("Dueling Health Set to 1");
            ecx = (ecx & ~(nuint)0xFF) | 1; // only the low byte changes
        }
        return ecx;
    }

    [Function([FunctionAttribute.Register.edx],
    FunctionAttribute.Register.edx, FunctionAttribute.StackCleanup.Callee)]
    public delegate void ShopItemSelected(int edx);
    internal static void OnShopItemSelected(int edx)
    {
        if (!Mod.GameInstance!.PrevInShop2)
        {
            return;
        }

        if (JokeShopMapIDs.Contains(Mod.GameInstance!.MapID2) && Mod.LHP2_AP!.SlotDataInstance!.ShuffleJokeSpells == 1)
        {
            Shops.HandleShopText(edx + SpellPurchOffset + 1); // Adding 1 to account for the first spell not being used
            return;
        }

        if (KnockturnMapIDs.Contains(Mod.GameInstance!.MapID2) && Mod.LHP2_AP!.SlotDataInstance!.ShuffleGoldBrickPurchases == 1)
        {
            Shops.HandleShopText(edx + GoldBrickPurchOffset);
            return;
        }

        if (LeakyMapIDs.Contains(Mod.GameInstance!.MapID2) && Mod.LHP2_AP!.SlotDataInstance!.ShuffleRedBricks != 1)
        {
            Shops.HandleShopText(edx + RedBrickPurchOffset);
            return;
        }
    }

    [Function([FunctionAttribute.Register.ebx],
    FunctionAttribute.Register.ebx, FunctionAttribute.StackCleanup.Callee)]
    public delegate void CharacterShopItemSelected(int ebx);
    internal static void OnCharacterShopItemSelected(int ebx)
    {
        if (MadamMalkinMapIDs.Contains(Mod.GameInstance!.MapID3) && Mod.LHP2_AP!.SlotDataInstance!.ShuffleCharacterTokens != 1)
        {
            int item = CharacterHandler.GetLevelTokenItemID(ebx);
            if (item == -1)
            {
                return;
            }
            Shops.HandleShopText(item);
        }
    }

    [Function([FunctionAttribute.Register.ebx],
    FunctionAttribute.Register.ebx, FunctionAttribute.StackCleanup.Callee)]
    public delegate void SendPlayerDeath(uint ebx);
    private static void OnSendPlayerDeath(uint ebx) => HandleSendPlayerDeath(ebx);

    // player: the character whose death is processed (EBX on 32-bit, R14 on 64-bit)
    internal unsafe static void HandleSendPlayerDeath(nuint ebx)
    {
        try
        {
            if (Mod.Configuration?.ArchipelagoOptions.DeathLink == Config.DeathLinkTag.On)
            {
                if (Mod.GameInstance!.Players == null)
                {
                    return;
                }
                nuint* playerBaseAddress = (nuint*)Addr.Player1Ptr;
                if (playerBaseAddress == null)
                {
                    return;
                }
                if (ebx == *playerBaseAddress)
                {
                    Helper.PrintToLog($"Send Death function. EBX: 0x{ebx:X}. PlayerAddress: 0x{*playerBaseAddress:X}");
                    Mod.GameInstance!.Players!.SendPlayerDeath();
                }
            }
        }
        catch (Exception e)
        {
            Mod.Logger!.WriteLine($"Game Crashed in OnSendPlayerDeath. {e}");
        }
    }

    [Function([FunctionAttribute.Register.ebx],
    FunctionAttribute.Register.ebx, FunctionAttribute.StackCleanup.Callee)]
    public delegate void SendPlayerKnockback(uint ebx);
    private static void OnSendPlayerKnockback(uint ebx) => HandleSendPlayerKnockback(ebx);

    // player: the character whose death is processed (EBX on 32-bit, R14 on 64-bit)
    internal unsafe static void HandleSendPlayerKnockback(nuint ebx)
    {
        try
        {
            if (Mod.Configuration?.ArchipelagoOptions.KnockbackLink == Config.KnockbackLinkTag.On)
            {
                if (Mod.GameInstance!.Players == null)
                {
                    return;
                }
                nuint* playerBaseAddress = (nuint*)Addr.Player1Ptr;
                if (playerBaseAddress == null)
                {
                    return;
                }
                if (ebx == *playerBaseAddress)
                {
                    // Helper.PrintToLog($"Send Knockback function. EBX: 0x{ebx:X}. PlayerAddress: 0x{*playerBaseAddress:X}");
                    Mod.GameInstance!.Players!.SendPlayerKnockback();
                }
            }
        }
        catch (Exception e)
        {
            Mod.Logger!.WriteLine($"Game Crashed in OnSendingKnockback. {e}");
        }
    }

    // [Function(CallingConventions.Cdecl)]
    // public delegate void DamagePlayer(int playerPtr, int damageTicks);

    // 4 loses 20 studs, 3 loses 200, 2 loses 1000, 1 loses 2000, 0 loses none
    [Function(CallingConventions.Cdecl)]
    public delegate uint LoseStuds(int playerPtr, int type);

    // [Function(CallingConventions.Cdecl)]
    // public delegate void KillPLayer(
    //     IntPtr playerPtr, // pointer to the player that is being killed
    //     uint deathType, // I believe this is death type, looks to be 4-5
    //     int unkown0, // Unkown int - looks to be 0 when called
    //     int unknown1, // unkown int - looks to be 1 when called
    //     IntPtr deathFlags, // pointer to array that contains all the death information & timers. Can pass 0
    //     int unkown2 // Unknown in - looks to be 0 when called
    // );

    [Function(CallingConventions.Cdecl)]
    public delegate void StudDropSpawner(
    int pVar9, // Address to some object type, probably the world? (Can be seen in harry2.exe+C5E358)
    uint fVar29, // Lower 4 digits of stud loss (game breaks it into 2 ints instead of 8 bytes)
    uint uVar7, // Upper 4 digits of stud loss (game breaks it into 2 ints instead of 8 bytes)
    int iVar17, // Unknown - looks to be 0 when called
    uint uVar5, // Unknown - looks to be 0 when called
    int iVar19, // Unknown - looks to be 0 when called
    IntPtr pcVar18, // Unknown Array at PlayerAddress + 0xfcc
    int puVar10, // Unknown - is a push 0
    uint uVar26, // Unknown - Looks to be a constant 0x40000000
    int iVar6, // Unknown - Looks to be playerAddress + 0x55
    float fVar22, // Unkown Float - Looks to be called with a constant 1
    float fVar20, // Unknown float - Looks to be the value at playerAddress + 0x1168
    float fVar23, // Unkown float - Looks to be a constant 0
    int iVar25, // Unkown int - looks to be a constant 1
    uint uVar8, // Unkown int - looks to be a constant 0
    byte cVar27, // Unkown Char - looks to push a constant 0
    byte cVar2, // Unknown Char - looks to push a constant 0
    int iVar34 // Unknown int - looks to be 0 when called
    );

    // Unknown is probably a bool. It seems to push 0 or 1, but I haven't been able to tell a difference when running it and Ghidra initially only thought there was self & 1 parameter
    [Function(CallingConventions.MicrosoftThiscall)]
    public delegate bool LoadMap(IntPtr self, uint mapID, uint unknown);

    [Function([FunctionAttribute.Register.edi, FunctionAttribute.Register.ecx],
    FunctionAttribute.Register.edi, FunctionAttribute.StackCleanup.Callee)]
    // edi is the stud value picked up and ebp is the address it is being written to
    public delegate void StudCollected(nuint edi, nuint ecx);
    internal static unsafe void OnStudCollected(nuint edi, nuint ecx)
    {
        nuint* studTotalAddress = *(nuint**)Addr.StudTotalPtr;
        nuint* inLevelP1StudAddress = (nuint*)Addr.InLevelStudsP1;
        nuint* inLevelP2StudAddress = (nuint*)Addr.InLevelStudsP2;
        // Helper.PrintToLog($"Stud Total Address: 0x{(nuint)studTotalAddress:X}");
        // Helper.PrintToLog($"inLevelP1StudAddress: 0x{(nuint)inLevelP1StudAddress:X}");
        // Helper.PrintToLog($"inLevelP2StudAddress: 0x{(nuint)inLevelP2StudAddress:X}");
        // Helper.PrintToLog($"edi: 0x{edi:X}");
        // Helper.PrintToLog($"ecx: 0x{ecx:X}");

        if (ecx == (nuint)inLevelP1StudAddress || ecx == (nuint)inLevelP2StudAddress)
        {
            *studTotalAddress += edi;
        }

        return;
    }

    [Function([FunctionAttribute.Register.eax],
    FunctionAttribute.Register.eax, FunctionAttribute.StackCleanup.Callee)]
    public delegate int CheckCutsceneMap(int eax);
    internal static int OnCheckCutsceneMap(int eax)
    {
        if (eax == 0x8F) // Map ID for 3 brotheres
            eax = 0x90; // Change Map ID back to inside Lovegood's 
        return eax;
    }

    private static void ResetItems()
    {
        HubHandler.ResetGoldBrickCount();
        HubHandler.ResetRedBrickUnlock();
        SpellHandler.ResetSpells();
        LevelHandler.ResetLevels();
        if (Mod.LHP2_AP!.SlotDataInstance!.ShuffleCharacterTokens != 2)
        {
            CharacterHandler.ResetTokens();
        }
        CharacterHandler.ResetUnlocks();
        CharacterHandler.UpdateDLCTokens();
        HubHandler.ResetHub();
    }

    public static void CheckAndReportLocation(int apID)
    {
        if (Mod.LHP2_AP!.IsLocationChecked(apID))
        {
            Helper.PrintToLog($"Location for AP ID: {apID} already checked");
            return;
        }
        Helper.PrintToLog($"Checking location for AP ID: {apID}");
        Mod.LHP2_AP!.CheckLocation(apID);
    }

    public const string WinConCode = "WINCON";
    private static long _lastWinConRequest;
    private static nint _codeAnswerText;

    // Shown as a message, and on the code screen if the player is still there
    private static void AnswerWinCon(string? message)
    {
        if (message == null)
        {
            Helper.PrintToLog("Cannot answer Win Con request. Message is null");
            return;
        }
        HintSystem.EnqueueMessage(message, 0);
        if (_codeAnswerText == 0)
            _codeAnswerText = System.Runtime.InteropServices.Marshal.AllocHGlobal(256);
        HintSystem.WriteTextToMemory(message, (nuint)_codeAnswerText);
    }

    private static long _lastAnsweredTime;
    private static nint _travelAnswerText;

    private const float CodeTextSeconds = 5f; // same as the game's accepted codes

    // Refused codes explain why under the code and in a message, with the game's refusal sound
    private static unsafe bool AnswerTravelCode(string code, int mapID, nint* text)
    {
        if (_travelAnswerText == 0)
            _travelAnswerText = System.Runtime.InteropServices.Marshal.AllocHGlobal(256);
        string? refusal = HubHandler.FastTravelBlocker(code);
        if (refusal != null)
        {
            // The game clears the text on every confirm and only starts its timer for accepted codes
            HintSystem.WriteTextToMemory($"{refusal}.", (nuint)_travelAnswerText);
            if (text != null)
            {
                *text = _travelAnswerText;
                if (Addr.CodeTextTimer != 0)
                    *(float*)Addr.CodeTextTimer = CodeTextSeconds;
            }

            // Held or repeated confirms ask again: at most one message every 2 s
            long now = Environment.TickCount64;
            if (now - _lastAnsweredTime > 2000)
            {
                _lastAnsweredTime = now;
                HintSystem.EnqueueMessage(refusal, 0);
            }
            return false;
        }

        return true;
    }

    // The game asks this slot about the codes it doesn't know; it never sets it itself
    public static unsafe void InstallCheatCodeCallback()
    {
        nuint slot = Addr.CheatCodeCallback;
        if (slot == 0)
        {
            Helper.PrintToLog("[Codes] Unknown-code slot not found: mod codes keep the refusal sound.");
            return;
        }
        if (*(nint*)slot != 0)
        {
            Helper.PrintToLog("[Codes] Unknown-code slot already in use, left as is.");
            return;
        }
        *(nint*)slot = (nint)(delegate* unmanaged[Cdecl]<byte*, nint*, int>)&OnUnknownCheatCode;
    }

    // Accepting plays the game's "code accepted" sound; the text shows under it for 5 s
    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static unsafe int OnUnknownCheatCode(byte* code, nint* text)
    {
        try
        {
            string entered = System.Runtime.InteropServices.Marshal.PtrToStringAnsi((nint)code) ?? "";
            int mapID;
            lock (Mod.GameInstance!.MapLock)
            {
                mapID = Mod.GameInstance?.MapID ?? 0;
            }
            if (FastTravelRequests.Contains(entered))
                return AnswerTravelCode(entered, mapID, text) ? 1 : 0;
            if (entered != WinConCode)
                return 0;
            var slotData = Mod.LHP2_AP!.SlotDataInstance!;
            if (slotData == null || slotData.EndGoal < 0 || slotData.NumberOfRequiredCrests < 0 || slotData.NumberOfRequiredHorcruxes < 0 || slotData.NumberOfRequiredLevels < 0)
            {
                Helper.PrintToLog("Can't check the win con for the player. 1 or more Slot Data values is missing");
                return 0;
            }

            int winConProgress = GetWinConProgress(slotData.EndGoal);
            int winConRequirement = GetWinConRequirement(slotData.EndGoal);

            // Built here too: this can run without CheckWinCon having answered first
            string? status = WinConStatus(slotData.EndGoal, winConProgress, winConRequirement);
            if (status != null)
            {
                if (_codeAnswerText == 0)
                    _codeAnswerText = System.Runtime.InteropServices.Marshal.AllocHGlobal(256);
                HintSystem.WriteTextToMemory(status, (nuint)_codeAnswerText);
            }
            Helper.PrintToLog($"[Codes] WINCON answered: {status ?? "no slot data"}");
            if (text != null && _codeAnswerText != 0)
                *text = _codeAnswerText;
            return 1;
        }
        catch (Exception ex)
        {
            Helper.PrintToLog($"[Codes] {ex.Message}");
            return 0;
        }
    }

    /* 
    This function is used to verify if the person has achieved their win con.
    It runs when either 1) the player enters "WINCON" into the cheat menu or
    2) the player completes The Flaw in The Plan. "requested" is whether it was
    the code rather than the game checking.
    */
    public static void CheckWinCon(bool requested = false)
    {
        // Get Slot data and make sure it isn't null
        var slotData = Mod.LHP2_AP!.SlotDataInstance!;
        if (slotData == null || slotData.EndGoal < 0 || slotData.NumberOfRequiredCrests < 0 || slotData.NumberOfRequiredHorcruxes < 0 || slotData.NumberOfRequiredLevels < 0)
        {
            Helper.PrintToLog("Can't check the win con for the player. 1 or more Slot Data values is missing");
            return;
        }

        // Get the Win Con Progress, Requirement, & create the status string
        int winConProgress = GetWinConProgress(slotData.EndGoal);
        int winConRequirement = GetWinConRequirement(slotData.EndGoal);
        string? status = WinConStatus(slotData.EndGoal, winConProgress, winConRequirement, out bool complete);

        if (status == null)
            return;

        Helper.PrintToLog(status);

        // If the player requested the win con check, write the beneath the Cheat Code
        if (requested)
            AnswerWinCon(status);

        // House Champion and Levels Beaten Win Con Check
        if (slotData.EndGoal > 0 && slotData.EndGoal < 3 && requested)
        {
            if (complete)
            {
                Mod.LHP2_AP!.Release();
            }
            return;
        }

        // Defeat Voldemort Win Con Check
        if (slotData.EndGoal == 0 && !requested)
        {
            // Check to see if previous level was The Flaw in the Plan
            if (Mod.GameInstance!.PrevLevelID == 27 || Mod.GameInstance!.LevelID == 27)
            {
                if (complete)
                {
                    Mod.LHP2_AP!.Release();
                }
            }
        }
    }

    // This function determines the player's progress towards their win con
    public static int GetWinConProgress(int endGoal)
    {
        // If end goal is missing or invalid, return
        if (endGoal < 0 || endGoal > 2)
        {
            return -1;
        }

        return endGoal switch
        {
            0 => Mod.LHP2_AP!.CountItemsCheckedInRange(440, 446), // Horcrux Count
            1 => GetCrestCount(), // Crest Count
            2 => Mod.LHP2_AP!.CountLocationsCheckedInRange(450, 473), // Levels Beaten Count
            _ => -1
        };
    }

    // This function takes the end goal and will return the player's win con requirement
    public static int GetWinConRequirement(int endGoal)
    {
        // If end goal is missing or invalid, return
        if (endGoal < 0 || endGoal > 2)
        {
            return -1;
        }

        return endGoal switch
        {
            0 => Mod.LHP2_AP!.SlotDataInstance!.NumberOfRequiredHorcruxes,
            1 => Mod.LHP2_AP!.SlotDataInstance!.NumberOfRequiredCrests,
            2 => Mod.LHP2_AP!.SlotDataInstance!.NumberOfRequiredLevels,
            _ => -1
        };
    }

    // This function calculates how many Hogwarts Crests the Player has received
    private static int GetCrestCount()
    {
        int crestsReceived = 0;
        for (int i = 0; i < 24; i++)
        {
            bool hasAllHouseCrests = true;
            for (int j = 0; j < 4; j++)
            {
                if (Mod.LHP2_AP!.CountItemsReceivedWithId(GryfCrestOffset + i + (24 * j)) == 0)
                {
                    hasAllHouseCrests = false;
                    break;
                }
            }
            if (hasAllHouseCrests)
            {
                crestsReceived++;
            }
        }
        return crestsReceived;
    }

    // This function: 1) creates the string that shows how close we are to beating a wincon and 2) determines 
    // if the player has beaten their game
    private static string? WinConStatus(int endGoal, int received, int required, out bool complete)
    {
        if (received < 0 || required < 0)
        {
            complete = false;
            return null;
        }

        complete = received >= required;
        return WinConStatus(endGoal, received, required);
    }

    // Overloaded function for when the complete bool isn't required
    public static string? WinConStatus(int endGoal, int received, int required)
    {
        return endGoal switch
        {
            0 => $"Horcruxes Collected: {received}/{required}",
            1 => $"Hogwarts Crests Received: {received}/{required}",
            2 => $"Levels Beaten: {received}/{required}",
            _ => null
        };
    }
}
