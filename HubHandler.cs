using System.Text;
using LHP2_Archi_Mod.Addresses;

namespace LHP2_Archi_Mod;

// Handles hub-related game state management, including collectibles, time travel, and map adjustments.
public class HubHandler
{
    public static unsafe byte* HubBaseAddress => *(byte**)Addr.HubBasePtr;
    private static unsafe byte* GoldBrickBaseAddress => *(byte**)Addr.GoldBrickBasePtr;
    private static unsafe byte* RedBrickPurchBaseAddress => *(byte**)Addr.RedBrickPurchasedPtr;
    private static unsafe long* StudTotalBaseAddress => *(long**)Addr.StudTotalPtr;
    // Mod storage inside the save: unused header bytes, same offsets on 32-bit and 64-bit
    private static bool ModSaveStorageAvailable => Off.PurpleStudCount >= 0 && Off.RedBrickSaveFile >= 0;
    private static unsafe ushort* PurpleCountAddress => (ushort*)((byte*)StudTotalBaseAddress - Off.PurpleStudCount);
    private static unsafe ushort* TrapArrayAddress => PurpleCountAddress + 0x1;
    private static unsafe byte* RedBrickSaveFileAddress => (byte*)StudTotalBaseAddress - Off.RedBrickSaveFile;
    private static unsafe byte* RedBrickEnabledAddress => (byte*)Addr.RedBrickEnabled;
    public static unsafe byte* GhostPathBaseAddress => *(byte**)Addr.LevelBasePtr;
    // Guards in case a signature is not found: the functions using them are then skipped
    private static bool MapFlagsAvailable => Addr.MapFlagsBasePtr != 0;
    private static unsafe bool WarpAvailable
    {
        get
        {
            if (Addr.HogwartsWarpBasePtr == 0 || HogwartWarpEntranceBaseAddress == null || SecondPointerWarp == null)
                return false;
            if (!GameVersion.Is64)
                return true;
            // 64-bit: only write if the object's vtable is inside the exe (LegoGameThing)
            nuint vtable = *(nuint*)SecondPointerWarp;
            return vtable > Mod.BaseAddress && vtable < Mod.BaseAddress + GameVersion.SizeOfImage;
        }
    }
    private static unsafe byte* MapFlagsBaseAddress => Addr.MapFlagsBasePtr == 0 ? null : *(byte**)Addr.MapFlagsBasePtr;
    private static unsafe byte* HogwartWarpEntranceBaseAddress => Addr.HogwartsWarpBasePtr == 0 ? null : *(byte**)Addr.HogwartsWarpBasePtr;
    private static unsafe byte* SecondPointerWarp => HogwartWarpEntranceBaseAddress == null ? null : *(byte**)(HogwartWarpEntranceBaseAddress + Off.PtrSize);

    // These are the bit flags that handle the different collectibles stored in the same memory address.
    [Flags]
    public enum BitMask
    {
        None = 0,
        SpecialFlag = 1 << 0,
        Entered = 1 << 2,
        RedBrick = 1 << 4,
        GoldBrick = 1 << 5,
        StudentInPeril = 1 << 6,
    }

    // This is a Dictionary that holds all Maps respective memory offset and as well as the Archi ID Offset - from start of the item/location table (i.e. tent will always be Archi ID+0, wilderness will always be Archi ID+1, etc.)
    private static readonly Dictionary<int, int> hubOffsets = new()
    {
        {0x32, 0}, // Y8 Tent
        {0x49A, 0}, // Y7 Tent
        {0x3E, 1}, // Y8 Wilderness
        {0x4A6, 1}, // Y7 Wilderness
        {0x4A, 2}, // Y8 Cafe
        {0x4B2, 2}, // Y7 Cafe
        {0x62, 3}, // Y8 London
        {0x4D6, 3}, // Y7 London
        {0x81E, 3}, // Y6 London
        {0xCF2, 3}, // Y5 London
        {0x6E, 4}, // Y8 King's Cross
        {0x4E2, 4}, // Y7 King's Cross
        {0x82A, 4}, // Y6 King's Cross
        {0xCFE, 4}, // Y5 King's Cross
        {0x86, 5}, // Y8 Hogsmeade Path
        {0x4FA, 5}, // Y7 Hogsmeade Path
        {0x842, 5}, // Y6 Hogsmeade Path
        {0x92, 6}, // Y8 Hogsmeade
        {0x506, 6}, // Y7 Hogsmeade
        {0x84E, 6}, // Y6 Hogsmeade
        {0x9E, 7}, // Y8 Hogsmeade Station
        {0x512, 7}, // Y7 Hogsmeade Station
        {0x866, 7}, // Y6 Hogsmeade Station
        {0xD22, 7}, // Y5 Hogsmeade Station
        {0xAA, 8}, // Y8 Hogwarts Path
        {0x51E, 8}, // Y7 Hogwarts Path
        {0x872, 8}, // Y6 Hogwarts Path
        {0xD3A, 8}, // Y5 Hogwarts Path
        {0xB6, 9}, // Y8 Herbology Greenhouse
        {0x52A, 9}, // Y7 Herbology Greenhouse
        {0x87E, 9}, // Y6 Herbology Greenhouse
        {0xD46, 9}, // Y5 Herbology Greenhouse
        {0xC2, 10}, // Y8 Training Grounds
        {0x536, 10}, // Y7 Training Grounds
        {0x88A, 10}, // Y6 Training Grounds
        {0xD52, 10}, // Y5 Training Grounds
        {0xCE, 11}, // Y8 Courtyard
        {0x542, 11}, // Y7 Courtyard
        {0x8A2, 11}, // Y6 Courtyard
        {0xD5E, 11}, // Y5 Courtyard
        {0xDA, 12}, // Y8 RoR Corridor
        {0x55A, 12}, // Y7 RoR Corridor
        {0x8AE, 12}, // Y6 RoR Corridor
        {0xD82, 12}, // Y5 RoR Corridor
        {0xE6, 13}, // Y8 Weasley Storage
        {0x566, 13}, // Y7 Weasley Storage
        {0x8BA, 13}, // Y6 Weasley Storage
        {0xD8E, 13}, // Y5 Weasley Storage
        {0xF2, 14}, // Y8 Weasley Courtyard
        {0x572, 14}, // Y7 Weasley Courtyard
        {0x8C6, 14}, // Y6 Weasley Courtyard
        {0xD9A, 14}, // Y5 Weasley Courtyard
        {0xFE, 15}, // Y8 Great Hall
        {0x57E, 15}, // Y7 Great Hall
        {0x8D2, 15}, // Y6 Great Hall
        {0xDB2, 15}, // Y5 Great Hall
        {0x10A, 16}, // Y8 Great Hall Lobby
        {0x58A, 16}, // Y7 Great Hall Lobby
        {0x8DE, 16}, // Y6 Great Hall Lobby
        {0xDBE, 16}, // Y5 Great Hall Lobby
        {0x116, 17}, // Y8 Black Lake
        {0x122, 18}, // Y8 Quidditch Pitch
        {0x12E, 19}, // Y8 Thestral Forest
        {0x596, 19}, // Y7 Thestral Forest
        {0x8EA, 19}, // Y6 Thestral Forest
        {0xDD6, 19}, // Y5 Thestral Forest
        {0x13A, 20}, // Y8 Hogwarts Grounds
        {0x5A2, 20}, // Y7 Hogwarts Grounds
        {0x8F6, 20}, // Y6 Hogwarts Grounds
        {0xDE2, 20}, // Y5 Hogwarts Grounds
        {0x146, 21}, // Y8 Ravenclaw Tower
        {0x5AE, 21}, // Y7 Ravenclaw Tower
        {0x902, 21}, // Y6 Ravenclaw Tower
        {0x152, 22}, // Y8 Gryffindor Common Room
        {0x5BA, 22}, // Y7 Gryffindor Common Room
        {0x90E, 22}, // Y6 Gryffindor Common Room
        {0xDEE, 22}, // Y5 Gryffindor Common Room
        {0x15E, 23}, // Y8 House Corridor
        {0x5C6, 23}, // Y7 House Corridor
        {0x91A, 23}, // Y6 House Corridor
        {0xDFA, 23}, // Y5 House Corridor
        {0x16A, 24}, // Y8 Astronomy Tower
        {0x5D2, 24}, // Y7 Astronomy Tower
        {0x896, 24}, // Y6 Astronomy Tower
        {0x176, 25}, // Y8 Agua Charms
        {0x5DE, 25}, // Y7 Agua Charms
        {0x926, 25}, // Y6 Agua Charms
        {0x182, 26}, // Y8 Diffindo Charms
        {0x5EA, 26}, // Y7 Diffindo Charms
        {0x932, 26}, // Y6 Diffindo Charms
        {0xE06, 26}, // Y5 Diffindo Charms
        {0x18E, 27}, // Y8 Potions Classroom
        {0x5F6, 27}, // Y7 Potions Classroom
        {0x93E, 27}, // Y6 Potions Classroom
        {0x19A, 28}, // Y8 Divination
        {0x602, 28}, // Y7 Divination
        {0x94A, 28}, // Y6 Divination
        {0xE12, 28}, // Y5 Divination
        {0x1A6, 29}, // Y8 DADA Classroom
        {0x60E, 29}, // Y7 DADA Classroom
        {0x956, 29}, // Y6 DADA Classroom
        {0xE1E, 29}, // Y5 DADA Classroom
        {0x1B2, 30}, // Y8 Divination Courtyard
        {0x61A, 30}, // Y7 Divination Courtyard
        {0x962, 30}, // Y6 Divination Courtyard
        {0xE2A, 30}, // Y5 Divination Courtyard
        {0x1BE, 31}, // Y8 Classroom Lobby
        {0x626, 31}, // Y7 Classroom Lobby
        {0x96E, 31}, // Y6 Classroom Lobby
        {0xE36, 31}, // Y5 Classroom Lobby
        {0x1D6, 32}, // Y8 Grand Staircase
        {0x63E, 32}, // Y7 Grand Staircase
        {0x986, 32}, // Y6 Grand Staircase
        {0xE4E, 32}, // Y5 Grand Staircase
        {0x1E2, 33}, // Y8 Library
        {0x64A, 33}, // Y7 Library
        {0x992, 33}, // Y6 Library
        {0x1EE, 34}, // Y8 Foyer
        {0x656, 34}, // Y7 Foyer
        {0x99E, 34}, // Y6 Foyer
        {0xE5A, 34}, // Y5 Foyer
        {0X112A, 35}, // Y8 Madam Malkin's
        {0x1172, 35}, // Y7 Madam Malkin's
        {0x11BA, 35}, // Y6 Madam Malkin's
        {0x11EA, 35}, // Y5 Madam Malkin's
        {0x1136, 36}, // Y8 Knockturn Alley
        {0x117E, 36}, // Y7 Knockturn Alley
        {0x11C6, 36}, // Y6 Knockturn Alley
        {0x120E, 36}, // Y5 Knockturn Alley
        {0x1142, 37}, // Y8 Leaky Cauldron
        {0x118A, 37}, // Y7 Leaky Cauldron
        {0x11D2, 37}, // Y6 Leaky Cauldron
        {0x121A, 37}, // Y5 Leaky Cauldron
        {0x114E, 38}, // Y8 WWW
        {0x1196, 38}, // Y7 WWW
        {0x11F6, 38}, // Y6 WWW
        {0x1226, 38}, // Y5 WWW
        {0x115A, 39}, // Y8 Diagon Alley
        {0x11A2, 39}, // Y7 Diagon Alley
        {0x1202, 39}, // Y6 Diagon Alley
        {0x1232, 39}, // Y5 Diagon Alley
    };

    // Helper function to convert from the address the game is going to write to, to the Archi ID offset
    public static int GetHubID(int offset)
    {
        // Use the same approach the game does to convert from assembly register to final offset in the container
        offset *= 4;
        offset += 2;
        return hubOffsets.TryGetValue(offset, out int ID) ? ID : -1;
    }

    // Helper function to Collect a Red Brick. Takes the Archi ID offset and looks up the memory offset
    public static unsafe void UnlockHubRB(int ID)
    {
        byte* hubBase = HubBaseAddress;
        if (hubBase == null)
        {
            Helper.PrintToLog("[Hub] Hub base address is null; cannot unlock red brick.");
            return;
        }

        var kvp = hubOffsets.FirstOrDefault(k => k.Value == ID);

        if (kvp.Key == 0 && kvp.Value == 0)
        {
            Helper.PrintToLog($"[Hub] Could not find Hub RB offset for ID {ID}");
            return;
        }

        byte* ptr = hubBase + (nuint)kvp.Key;

        Helper.SetBit(ptr, (byte)BitMask.RedBrick);
    }

    // Helper function to unlock a Hub SIP. Takes the Archi ID offset and looks up the memory offset
    public static unsafe void UnlockHubSIP(int ID)
    {
        byte* hubBase = HubBaseAddress;
        if (hubBase == null)
        {
            Helper.PrintToLog("[Hub] Hub base address is null; cannot unlock student in peril.");
            return;
        }

        var kvp = hubOffsets.FirstOrDefault(k => k.Value == ID);

        if (kvp.Key == 0 && kvp.Value == 0)
        {
            Helper.PrintToLog($"[Hub] Could not find Hub SIP offset for ID {ID}");
            return;
        }

        byte* ptr = hubBase + (nuint)kvp.Key;

        Helper.SetBit(ptr, (byte)BitMask.StudentInPeril);
    }

    /// <summary>
    /// Resets hub collectibles (red bricks and students in peril) for game state transitions.
    /// </summary>
    public static unsafe void ResetHub()
    {
        byte* hubBase = HubBaseAddress;
        if (hubBase == null)
        {
            Helper.PrintToLog("[Hub] Hub base address is null; cannot reset hub collectibles.");
            return;
        }

        bool shuffleRedbricks = Mod.LHP2_AP!.SlotDataInstance!.ShuffleRedBricks != 2;
        foreach (var kvp in hubOffsets)
        {
            byte* ptr = hubBase + (nuint)kvp.Key;

            if (shuffleRedbricks)
            {
                Helper.ClearBit(ptr, (byte)BitMask.RedBrick);
            }
            Helper.ClearBit(ptr, (byte)BitMask.StudentInPeril);
        }
    }


    /// <summary>
    /// Unlocks a purchased red brick by converting the Archi ID to a bit array index.
    /// </summary>
    /// <param name="id">The Archi ID of the purchased red brick.</param>
    public static unsafe void ReceivedRedBrickUnlock(int id)
    {
        int byteOffset = id / 8;
        int bitOffset = id % 8;

        byte* baseAddress = RedBrickPurchBaseAddress;
        if (baseAddress == null)
        {
            Helper.PrintToLog("[Hub] Purchased red brick address is null; cannot unlock red brick.");
            return;
        }

        byte* ptr = baseAddress + byteOffset;

        Helper.SetBit(ptr, bitOffset);
    }

    /// <summary>
    /// Resets the purchased red brick unlock array for game state transitions.
    /// </summary>
    public static unsafe void ResetRedBrickUnlock()
    {
        byte* baseAddress = RedBrickPurchBaseAddress;
        if (baseAddress == null)
        {
            Helper.PrintToLog("[Hub] Purchased red brick address is null; cannot reset red brick unlocks.");
            return;
        }

        for (int i = 0; i < 3; i++)
        {
            byte* ptr = baseAddress + i;
            Helper.ClearByte(ptr);
        }
    }

    /*
    This is a QOL update that we wrote to automatically enable the same red bricks that the player had enabled prior to reloading the save file since that is only a feature in the Collection edition.
    We run this save feature after the player leaves the Extras menu.
    */
    public static unsafe void SaveRedBricksEnabled()
    {
        if (!ModSaveStorageAvailable)
        {
            Helper.PrintToLog("[Hub] Saving the enabled red bricks is disabled (save storage unavailable).");
            return;
        }
        byte* redBrickEnabledBase = RedBrickEnabledAddress;
        byte* redBrickSaveFileBase = RedBrickSaveFileAddress;
        if (redBrickEnabledBase == null || redBrickSaveFileBase == null)
        {
            Helper.PrintToLog("[Hub] Red brick save addresses are null; cannot save enabled red bricks.");
            return;
        }

        // Create a new byte array with 24 bits, 1 for each red brick
        byte[] enabledArray = new byte[3];
        for (int i = 0; i < 24; i++)
        {
            // Each Red Brick Enabled/Disabled is a byte, 0x18 bytes apart (0x20 on 64-bit)
            byte* ptr = redBrickEnabledBase + i * Off.RedBrickShopStride;
            bool isEnabled = *ptr != 0;

            if (isEnabled)
            {
                // Convert from byte index to bit index
                int byteIndex = i / 8;
                int bitIndex = i % 8;
                // Write to the new array when it is enabled
                enabledArray[byteIndex] |= (byte)(1 << bitIndex);
            }
        }
        // Write our new array to the save file address that we determine would be appropriate.
        for (int i = 0; i < 3; i++)
        {
            *(redBrickSaveFileBase + i) = enabledArray[i];
        }
    }

    // This helper function is the inverse of the one above. It reads the save file and enables the red bricks as applicable.
    public static unsafe void LoadRedBricksEnabled()
    {
        if (!ModSaveStorageAvailable)
        {
            Helper.PrintToLog("[Hub] Restoring the enabled red bricks is disabled (save storage unavailable).");
            return;
        }
        byte* redBrickEnabledBase = RedBrickEnabledAddress;
        byte* redBrickSaveFileBase = RedBrickSaveFileAddress;
        if (redBrickEnabledBase == null || redBrickSaveFileBase == null)
        {
            Helper.PrintToLog("[Hub] Red brick save addresses are null; cannot restore enabled red bricks.");
            return;
        }

        byte[] enabledArray = new byte[3];
        for (int i = 0; i < 3; i++)
        {
            enabledArray[i] = *(redBrickSaveFileBase + i);
        }
        for (int i = 0; i < 24; i++)
        {
            int byteIndex = i / 8;
            int bitIndex = i % 8;
            bool isEnabled = (enabledArray[byteIndex] & (1 << bitIndex)) != 0;
            byte* ptr = redBrickEnabledBase + i * Off.RedBrickShopStride;
            *ptr = isEnabled ? (byte)1 : (byte)0;
        }
    }

    // This is a helper function to handle when the player receives an item we don't want them to receive multiple times
    public static unsafe void HandleSaveFileItems(int itemID, bool isTrap)
    {
        // Because we switch between game states, verify the count of items we don't want them to receive multiple times
        int itemCount = Mod.LHP2_AP!.CountItemsReceivedWithId(itemID);

        if (itemCount == 0)
        {
            return;
        }

        if (!ModSaveStorageAvailable)
        {
            Helper.PrintToLog("[Hub] Purple studs not applied (save storage unavailable).");
            return;
        }

        if (StudTotalBaseAddress == null || PurpleCountAddress == null)
        {
            Helper.PrintToLog($"Can't Update Item Received Total, null pointer for Stud Total Address");
            return;
        }

        ushort* address = isTrap ? TrapArrayAddress : PurpleCountAddress;
        if (isTrap)
        {
            ushort offset = (ushort)(itemID - 800);
            address += offset;
        }
        int studDenomination = itemID switch
        {
            750 => 10,
            751 => 100,
            752 => 1000,
            753 => 10000,
            _ => 0
        };

        // Helper.PrintToLog($"Address: 0x{(nuint)address:X}");
        // Helper.PrintToLog($"Stud Total address 0x{(nuint)StudTotalBaseAddress:X}");
        // Helper.PrintToLog($"Item Count: {itemCount}");
        // Helper.PrintToLog($"Value in Memory: {*address}");

        while (*address < itemCount)
        {
            if (Mod.GameInstance!.Players == null)
            {
                Mod.LHP2_AP!.EnqueueInstantItem(itemID);
                return;
            }

            if (!isTrap)
            {
                *StudTotalBaseAddress += studDenomination;
            }
            else
            {
                Mod.GameInstance!.Players.ReceiveTrap(itemID);
            }
            *address += 1;
        }
    }

    public static byte GoldBrickCount { get; private set; } = 0;

    /* 
    Instead of writing Gold Bricks to the specific location (i.e. Diagon Alley Gold Brick), we just increase the total and display the updated count.
    Initially we were going to have only individual GBs, however, since the game them tied to other items/spells, we decided to make it so they were packs of 5.
    */
    public static void ReceivedGoldBrick(int id)
    {
        if (id == 700)
        {
            GoldBrickCount++;
        }
        else if (id == 701)
        {
            GoldBrickCount += 5;
        }
    }

    // This helper function runs when pausing the menu to make sure that we display the correct count of GBs
    // TODO: Update this to use the AP count function rather than a separate variable.
    public static unsafe void UpdateGoldBrickCount()
    {
        byte* baseAddress = GoldBrickBaseAddress;
        if (baseAddress == null)
        {
            Helper.PrintToLog("Can't Show Gold Bricks, GoldBrickBaseAddress is null.");
            return;
        }
        byte* ptr = baseAddress + Off.GoldBrickCount;
        *ptr = GoldBrickCount;
    }

    // This helper function resets the gold count variable to 0
    public static void ResetGoldBrickCount()
    {
        GoldBrickCount = 0;
    }

    private static Dictionary<string, Map>? GameMaps;
    private static unsafe ushort* Y5MapBase => *(ushort**)Addr.MapY5Ptr; // Y5 London
    private static unsafe ushort* Y6MapBase => *(ushort**)Addr.MapY6Ptr; // Y6 London
    private static unsafe ushort* Y7MapBase => *(ushort**)Addr.MapY7Ptr; // Y7 London
    private static unsafe ushort* Y8MapBase => *(ushort**)Addr.MapY8Ptr; // Y8 London
    private static unsafe ushort* DarkTimesMapBase => *(ushort**)Addr.MapDarkTimesPtr; // Dark Times
    private static unsafe ushort* Y5DiagonMapBase => *(ushort**)Addr.MapY5DiagonPtr; // Y5 Diagon

    // ushort offsets into 0xA0-byte map records (field +0x64); 64-bit: 0x118 bytes, +0xC0
    private static unsafe ushort* MapField(ushort* recordBase, int ushortOffset)
    {
        if (!Addresses.GameVersion.Is64)
            return recordBase + ushortOffset;
        int k = Math.DivRem(ushortOffset - 0x32, 0x50, out int remainder);
        if (remainder != 0)
            throw new InvalidOperationException($"Unexpected map offset: {ushortOffset:X}");
        return (ushort*)((byte*)recordBase + (nint)k * Off.MapRecordSize + Off.MapRecordConstant);
    }

    public static unsafe void InitializeGameMaps()
    {
        if (GameMaps != null)
            return;

        if (Y5MapBase == null || Y6MapBase == null || Y7MapBase == null || Y8MapBase == null
            || DarkTimesMapBase == null || Y5DiagonMapBase == null)
        {
            Helper.PrintToLog("[Hub] Map constants are unavailable; fast travel maps were not initialized.");
            return;
        }

        GameMaps = new Dictionary<string, Map>
        {
            { "Y5London", new Map("Y5London", MapField(Y5MapBase, 0x32)) },
            { "Y6London", new Map("Y6London", MapField(Y6MapBase, 0x32)) },
            { "Y7London", new Map("Y7London", MapField(Y7MapBase, 0x32)) },
            { "Y8London", new Map("Y8London", MapField(Y8MapBase, 0x32)) },
            { "Y7Cafe", new Map("Y7Cafe", MapField(Y7MapBase, -0xF0 + 0x32))},
            // { "Y8Cafe", new Map("Y8Cafe", MapField(Y8MapBase, -0xA0 + 0x32))},
            { "Y5Foyer", new Map("Y5Foyer", MapField(Y5MapBase, 0x960 + 0x32)) },
            { "Y6Foyer", new Map("Y6Foyer", MapField(Y6MapBase, 0xA00 + 0x32)) },
            { "Y7Foyer", new Map("Y7Foyer", MapField(Y7MapBase, 0xA00 + 0x32)) },
            { "Y8Foyer", new Map("Y8Foyer", MapField(Y8MapBase, 0xA50 + 0x32)) },
            { "Y5ClassLobby", new Map("Y5ClassLobby", MapField(Y5MapBase, 0x870 + 0x32)) },
            { "Y6ClassLobby", new Map("Y6ClassLobby", MapField(Y6MapBase, 0x8C0 + 0x32)) },
            { "Y7ClassLobby", new Map("Y7ClassLobby", MapField(Y7MapBase, 0x8C0 + 0x32)) },
            { "Y8ClassLobby", new Map("Y8ClassLobby", MapField(Y8MapBase, 0x910 + 0x32)) },
            { "Y5Quad", new Map("Y5Quad", MapField(Y5MapBase, 0x2D0 + 0x32)) },
            { "Y6Quad", new Map("Y6Quad", MapField(Y6MapBase, 0x370 + 0x32)) },
            { "Y7Quad", new Map("Y7Quad", MapField(Y7MapBase, 0x2D0 + 0x32)) },
            { "Y8Quad", new Map("Y8Quad", MapField(Y8MapBase, 0x2D0 + 0x32)) },
            { "Y6Library", new Map("Y6Library", MapField(Y6MapBase, 0x9B0 + 0x32)) },
            { "Y7Library", new Map("Y7Library", MapField(Y7MapBase, 0x9B0 + 0x32)) },
            { "Y8Library", new Map("Y8Library", MapField(Y8MapBase, 0xA00 + 0x32)) },
            { "Y6Potions", new Map("Y6Potions", MapField(Y6MapBase, 0x780 + 0x32)) },
            { "Y7Potions", new Map("Y7Potions", MapField(Y7MapBase, 0x780 + 0x32)) },
            { "Y8Potions", new Map("Y8Potions", MapField(Y8MapBase, 0x7D0 + 0x32)) },
            { "Y5ROR", new Map("Y5ROR", MapField(Y5MapBase, 0x3C0 + 0x32)) },
            { "Y6ROR", new Map("Y6ROR", MapField(Y6MapBase, 0x3C0 + 0x32)) },
            { "Y7ROR", new Map("Y7ROR", MapField(Y7MapBase, 0x370 + 0x32)) },
            { "Y8ROR", new Map("Y8ROR", MapField(Y8MapBase, 0x320 + 0x32)) },
            { "Y5Divination", new Map("Y5Divination", MapField(Y5MapBase, 0x780 + 0x32)) },
            { "Y6Divination", new Map("Y6Divination", MapField(Y6MapBase, 0x7D0 + 0x32)) },
            { "Y7Divination", new Map("Y7Divination", MapField(Y7MapBase, 0x7D0 + 0x32)) },
            { "Y8Divination", new Map("Y8Divination", MapField(Y8MapBase, 0x820 + 0x32)) },
            { "Y6HogsmeadePath", new Map("Y6HogsmeadePath", MapField(Y6MapBase, 0xF0 + 0x32)) },
            { "Y7HogsmeadePath", new Map("Y7HogsmeadePath", MapField(Y7MapBase, 0xF0 + 0x32)) },
            { "Y8HogsmeadePath", new Map("Y8HogsmeadePath", MapField(Y8MapBase, 0xF0 + 0x32)) },
            { "Y6Hogsmeade", new Map("Y6Hogsmeade", MapField(Y6MapBase, 0x140 + 0x32)) },
            { "Y7Hogsmeade", new Map("Y7Hogsmeade", MapField(Y7MapBase, 0x140 + 0x32)) },
            { "Y8Hogsmeade", new Map("Y8Hogsmeade", MapField(Y8MapBase, 0x140 + 0x32)) },
            { "Y6AstronomyTower", new Map("Y6AstronomyTower", MapField(Y6MapBase, 0x320 + 0x32)) },
            { "Y7AstronomyTower", new Map("Y7AstronomyTower", MapField(Y7MapBase, 0x690 + 0x32)) },
            { "Y8AstronomyTower", new Map("Y8AstronomyTower", MapField(Y8MapBase, 0x6E0 + 0x32)) },
            { "Y6RavenclawTower", new Map("Y6RavenclawTower", MapField(Y6MapBase, 0x5F0 + 0x32)) },
            { "Y7RavenclawTower", new Map("Y7RavenclawTower", MapField(Y7MapBase, 0x5A0 + 0x32)) },
            { "Y8RavenclawTower", new Map("Y8RavenclawTower", MapField(Y8MapBase, 0x5F0 + 0x32)) },
            { "Y6AguaCharms", new Map("Y6AguaCharms", MapField(Y6MapBase, 0x6E0 + 0x32)) },
            { "Y7AguaCharms", new Map("Y7AguaCharms", MapField(Y7MapBase, 0x6E0 + 0x32)) },
            { "Y8AguaCharms", new Map("Y8AguaCharms", MapField(Y8MapBase, 0x730 + 0x32)) },
            { "Y5DivinationCourtyard", new Map("Y5DivinationCourtyard", MapField(Y5MapBase, 0x820 + 0x32))},
            { "Y5DiagonAlley", new Map("Y5DiagonAlley", MapField(Y5DiagonMapBase, 0x32)) },
            { "Y5DormLobby", new Map("Y5DormLobby", MapField(Y5MapBase, 0x6E0 + 0x32)) },
            { "Y5HogwartsPath", new Map("Y5HogwartsPath", MapField(Y5MapBase, 0x1E0 + 0x32)) },
            { "Y5Grounds", new Map("Y5Grounds", MapField(Y5MapBase, 0x640 + 0x32)) },
            { "Y6Grounds", new Map("Y6Grounds", MapField(Y6MapBase, 0x5A0 + 0x32)) },
            { "Y7Grounds", new Map("Y7Grounds", MapField(Y7MapBase, 0x550 + 0x32)) },
            { "Y8Grounds", new Map("Y8Grounds", MapField(Y8MapBase, 0x5A0 + 0x32)) },
            { "Y8Quidditch", new Map("Y8Quidditch", MapField(Y8MapBase, 0x500 + 0x32)) },
            { "Y8BlackLake", new Map("Y8BlackLake", MapField(Y8MapBase, 0x4B0 + 0x32)) },
            { "DarkTimes", new Map("DarkTimes", MapField(DarkTimesMapBase, 0x32)) },
            { "OutOfRetirement", new Map("OutOfRetirement", MapField(DarkTimesMapBase, -0x1AFE))},
            { "TheSevenHarrys", new Map("TheSevenHarrys", MapField(DarkTimesMapBase, -0x3C1E))},
            { "TheThiefsDownfall", new Map("TheThiefsDownfall", MapField(DarkTimesMapBase, -0x54CE))},
        };
    }

    // The following function is our current implementation of how to time travel & Fast Travel back to Hogwarts.
    public static void FastTravel(string mapRequested)
    {

        string? blocker = FastTravelBlocker(mapRequested);
        if (blocker != null)
        {
            Helper.PrintToLog(blocker);
            return;
        }

        if (!TryGetTargetYear(mapRequested, out int year))
        {
            Helper.PrintToLog($"Unknown Year Requested: {mapRequested}.");
            return;
        }

        AdjustHubMaps(year);

        Map? destinationMap = TryGetFastTravelMapValue(mapRequested);
        if (destinationMap == null)
        {
            Helper.PrintToLog($"Unknown fast travel destination: {mapRequested}.");
            return;
        }

        LoadNewMap(destinationMap.MapConstant);
    }

    // This function loads the new map
    private static void LoadNewMap(uint map)
    {
        // 32 bit +0x4114F0 for function address, +0xAE0C5C for "this"
        // 64 bit +0x59CDA0 for function address, +0x17F83A8 for "this
        var loadMapFunction = Mod._hooks!.CreateWrapper<Game.LoadMap>(
        (nint)Addr.LoadMapFunction,
        out nint loadMapAddress
        );

        if (loadMapFunction == null)
        {
            Helper.PrintToLog("Can't Load Map, function null");
            return;
        }
        loadMapFunction((nint)Addr.MapVTableAddress, map, 0);
    }

    // This functions returns a string which states why the player can't travel yet.
    // String will be null if they can
    public static unsafe string? FastTravelBlocker(string mapRequested)
    {
        // Check if Player is in Hub
        int levelID = Mod.GameInstance!.LevelID;
        if (levelID < 1 || levelID > 4)
        {
            return "Please return to the hub to fast travel";
        }

        byte* ghostPathBase = GhostPathBaseAddress;
        if (ghostPathBase == null)
        {
            Helper.PrintToLog("[Hub] Ghost path address is null; cannot check fast travel requirements.");
            return "Fast travel is unavailable right now";
        }

        // Check if DADA banned is completed (game doesn't like it if not)
        byte* y5GhostPtr = ghostPathBase + 0x20;
        if (Helper.IsBitUnset(y5GhostPtr, 2))
        {
            return "Complete the DADA Banned lesson before changing years";
        }

        // Check if Y6 Feast is complete prior to travelling to Y6 Hogwarts
        byte* y6GhostPtr = ghostPathBase + 0x34;
        if (mapRequested[1] == '6' && mapRequested != "Y6LOND" && Helper.IsBitUnset(y6GhostPtr, 3))
        {
            return "Complete the Y6 Start of Term Feast first";
        }

        // Check if Y5 or Y6 has been completed prior to travelling to Y7 or Y8
        if ((mapRequested[1] == '7' || mapRequested[1] == '8')
            && Mod.Configuration?.ArchipelagoOptions.FastTravelOverride == Configuration.Config.FastTravelOverride.Off)
        {
            byte* y5GhostPtr2 = y5GhostPtr + 1;
            byte* y6GhostPtr2 = y6GhostPtr + 1;
            bool isY5Complete = Helper.IsBitSet(y5GhostPtr2, 6);
            bool isY6Complete = Helper.IsBitSet(y6GhostPtr2, 5);
            if (!isY5Complete && !isY6Complete)
                return "Finish Y5 or Y6 before traveling to Y7 or Y8";
        }

        // Check if Lumos has been received prior to travelling to Grounds
        if (mapRequested.Contains("GROU"))
        {
            return Mod.LHP2_AP!.CountItemsReceivedWithId(999) > 0 ? null : "Cannot fast travel here without lumos";
        }

        // Check if Diffindo has been received prior to travelling to Divination
        if (mapRequested.Contains("DIVI"))
        {
            return Mod.LHP2_AP!.CountItemsReceivedWithId(998) > 0 ? null : "Cannot fast travel here without diffindo";
        }
        return null;
    }

    // // Shown when a travel code is accepted, e.g. "Y6QUAD" -> "Year 6 Quad"
    // public static string FastTravelDestinationName(string mapRequested)
    // {
    //     string place = mapRequested[2..] switch
    //     {
    //         "LOND" => "London",
    //         "FOYE" => "Foyer",
    //         "QUAD" => "Quad",
    //         "ROOM" => "Room of Requirement",
    //         "GROU" => "Grounds",
    //         "DIVI" => "Divination",
    //         "HOGS" => "Hogsmeade",
    //         _ => mapRequested[2..]
    //     };
    //     return $"Year {mapRequested[1]} {place}";
    // }

    private static Map? LookUpMap(string mapKey)
    {
        return GameMaps!.TryGetValue(mapKey, out Map? map)
        ? map
        : null;
    }

    private static Map? GetCurrentLondonConstantPtr(int levelId)
    {
        string? mapKey = levelId switch
        {
            1 => "Y5London",
            2 => "Y6London",
            3 => "Y7London",
            4 => "Y8London",
            _ => null
        };

        if (mapKey == null || GameMaps == null)
        {
            return null;
        }

        return LookUpMap(mapKey);
    }

    private static bool TryGetTargetYear(string mapRequested, out int year)
    {
        year = 0;
        if (string.IsNullOrEmpty(mapRequested) || mapRequested.Length < 2 || mapRequested[0] != 'Y')
        {
            return false;
        }

        year = mapRequested[1] switch
        {
            '5' => 5,
            '6' => 6,
            '7' => 7,
            '8' => 8,
            _ => 0
        };

        return year != 0;
    }

    private static Map? TryGetFastTravelMapValue(string mapRequested)
    {

        string? mapKey = mapRequested switch
        {
            "Y5LOND" => "Y5London",
            "Y6LOND" => "Y6London",
            "Y7LOND" => "Y7London",
            "Y8LOND" => "Y8London",
            "Y5FOYE" => "Y5Foyer",
            "Y6FOYE" => "Y6Foyer",
            "Y7FOYE" => "Y7Foyer",
            "Y8FOYE" => "Y8Foyer",
            "Y5QUAD" => "Y5Quad",
            "Y6QUAD" => "Y6Quad",
            "Y7QUAD" => "Y7Quad",
            "Y8QUAD" => "Y8Quad",
            "Y5GROU" => "Y5Grounds",
            "Y6GROU" => "Y6Grounds",
            "Y7GROU" => "Y7Grounds",
            "Y8GROU" => "Y8Grounds",
            "Y5ROOM" => "Y5ROR",
            "Y6ROOM" => "Y6ROR",
            "Y7ROOM" => "Y7ROR",
            "Y8ROOM" => "Y8ROR",
            "Y5DIVI" => "Y5Divination",
            "Y6DIVI" => "Y6Divination",
            "Y7DIVI" => "Y7Divination",
            "Y8DIVI" => "Y8Divination",
            "Y6HOGS" => "Y6Hogsmeade",
            "Y7HOGS" => "Y7Hogsmeade",
            "Y8HOGS" => "Y8Hogsmeade",
            _ => null
        };

        if (mapKey == null || GameMaps == null)
        {
            return null;
        }

        return LookUpMap(mapKey);
    }

    /*
    These following functions are used to update the Map ID Constant for Out of Retirement, The Seven Harrys, and The Thief's Downfall. In story mode, the Leaky2London loading zone is updated to send you to 1 of these 3 levels. As such, we are updating the Map Constants so that it sends the player to London instead of sending them to the level. We change all 3 of them, cause sometimes they don't transfer very well across time travelling.
    */
    public static void ChangeLeakyLoadingZones(int level)
    {
        Map? map = level switch
        {
            1 => LookUpMap("Y5London"),
            2 => LookUpMap("Y6London"),
            3 => LookUpMap("Y7London"),
            4 => LookUpMap("Y8London"),
            _ => null
        };

        if (map == null)
        {
            Helper.PrintToLog($"Could not properly adjust Leaky loading zone. Level: {level}");
            return;
        }
        AdjustLeakyMapConstants(map.MapConstant, map.EntranceConstant);
    }

    // Broken out into a separate function cause time travel wasn't always working so they need to be updated often
    private static void AdjustLeakyMapConstants(ushort mapValue, byte entranceValue)
    {
        Map? OutOfRetirement = LookUpMap("OutOfRetirement");
        Map? TheSevenHarrys = LookUpMap("TheSevenHarrys");
        Map? TheThiefsDownfall = LookUpMap("TheThiefsDownfall");

        if (OutOfRetirement == null || TheSevenHarrys == null || TheThiefsDownfall == null)
        {
            Helper.PrintToLog("One of the Level Map's is Null. Please alert a dev.");
            return;
        }

        OutOfRetirement.UpdateMap(mapValue);
        OutOfRetirement.UpdateEntrance(entranceValue);
        TheSevenHarrys.UpdateMap(mapValue);
        TheSevenHarrys.UpdateEntrance(entranceValue);
        TheThiefsDownfall.UpdateMap(mapValue);
        TheThiefsDownfall.UpdateEntrance(entranceValue);

    }

    // This function returns the Level Map IDs back to their intended ID. Used upon level selector opening
    public static void RestoreLeakyLoadingZones()
    {
        Map? OutOfRetirement = LookUpMap("OutOfRetirement");
        Map? TheSevenHarrys = LookUpMap("TheSevenHarrys");
        Map? TheThiefsDownfall = LookUpMap("TheThiefsDownfall");

        if (OutOfRetirement == null || TheSevenHarrys == null || TheThiefsDownfall == null)
        {
            Helper.PrintToLog("One of the Level Maps is Null. Please alert a dev.");
            return;
        }

        OutOfRetirement.RestoreMap();
        TheSevenHarrys.RestoreMap();
        TheThiefsDownfall.RestoreMap();
    }

    // // This helper function fixes the constants if the player leaves Leaky Cualdron
    // public static void VerifyLondonMapIDs()
    // {
    //     Map? Y5 = LookUpMap("Y5London");
    //     Map? Y6 = LookUpMap("Y6London");
    //     Map? Y7 = LookUpMap("Y7London");
    //     Map? Y8 = LookUpMap("Y8London");

    //     if (Y5 == null || Y6 == null || Y7 == null || Y8 == null)
    //     {
    //         Helper.PrintToLog("One of the London Maps is Null. Please alert a dev.");
    //         return;
    //     }

    //     Y5.RestoreMap();
    //     Y6.RestoreMap();
    //     Y7.RestoreMap();
    //     Y8.RestoreMap();

    // }

    public static void UpdateDarkTimesMap()
    {
        Map? DarkTimes = LookUpMap("DarkTimes");
        Map? Diagon = LookUpMap("Y5DiagonAlley");

        if (DarkTimes == null || Diagon == null)
        {
            Helper.PrintToLog("Dark Times is Null. Please Report to a dev.");
            return;
        }

        DarkTimes.UpdateMap(Diagon.MapConstant);
        DarkTimes.UpdateEntrance(Diagon.EntranceConstant);
    }

    public static void RestoreDarkTimesMap()
    {
        Map? DarkTimes = LookUpMap("DarkTimes");

        if (DarkTimes == null)
        {
            Helper.PrintToLog("Dark Times is Null. Please Report to a dev.");
            return;
        }

        DarkTimes.RestoreMap();
    }

    // The missing maps will make you time travel to a different year, these next series of functions are to change the Map constants in the future years so you don't time travel.
    public static void UpdateMissingMapConstants(int level)
    {
        if (level < 1 || level > 4)
        {
            return;
        }

        bool applyY5Overrides = level == 1;

        SetFutureYearMapConstants(LookUpMap("Y6Library"), LookUpMap("Y7Library"), LookUpMap("Y8Library"),
            applyY5Overrides ? LookUpMap("Y5Foyer") : null);

        SetFutureYearMapConstants(LookUpMap("Y6Potions"), LookUpMap("Y7Potions"), LookUpMap("Y8Potions"),
            applyY5Overrides ? LookUpMap("Y5ClassLobby") : null);

        SetFutureYearMapConstants(LookUpMap("Y6HogsmeadePath"), LookUpMap("Y7HogsmeadePath"), LookUpMap("Y8HogsmeadePath"), applyY5Overrides ? LookUpMap("Y5HogwartsPath") : null);

        SetFutureYearMapConstants(LookUpMap("Y6AstronomyTower"), LookUpMap("Y7AstronomyTower"), LookUpMap("Y8AstronomyTower"), applyY5Overrides ? LookUpMap("Y5DivinationCourtyard") : null);

        SetFutureYearMapConstants(LookUpMap("Y6RavenclawTower"), LookUpMap("Y7RavenclawTower"), LookUpMap("Y8RavenclawTower"), applyY5Overrides ? LookUpMap("Y5DormLobby") : null);

        SetFutureYearMapConstants(LookUpMap("Y6AguaCharms"), LookUpMap("Y7AguaCharms"), LookUpMap("Y8AguaCharms"),
            applyY5Overrides ? LookUpMap("Y5ClassLobby") : null);

        Map? groundsMap = level switch
        {
            1 => LookUpMap("Y5Grounds"),
            2 => LookUpMap("Y6Grounds"),
            3 => LookUpMap("Y7Grounds"),
            _ => null
        };

        SetSingleMapConstant(LookUpMap("Y8Quidditch"), groundsMap);
        SetSingleMapConstant(LookUpMap("Y8BlackLake"), groundsMap);

        Map? londonMap = level switch
        {
            1 => LookUpMap("Y5London"),
            2 => LookUpMap("Y6London"),
            _ => null
        };

        SetSingleMapConstant(LookUpMap("Y7Cafe"), londonMap);
    }

    private static void SetFutureYearMapConstants(
        Map? y6Map,
        Map? y7Map,
        Map? y8Map,
        Map? connectedMap)
    {
        if (y6Map == null || y7Map == null || y8Map == null)
        {
            Helper.PrintToLog("Cannot fix Missing Map, one or more maps are missing from the Dictionary");
            return;
        }
        if (connectedMap != null)
        {
            y6Map.UpdateMap(connectedMap.MapConstant);
            y6Map.UpdateEntrance(connectedMap.EntranceConstant);
            y7Map.UpdateMap(connectedMap.MapConstant);
            y7Map.UpdateEntrance(connectedMap.EntranceConstant);
            y8Map.UpdateMap(connectedMap.MapConstant);
            y8Map.UpdateEntrance(connectedMap.EntranceConstant);
        }
        else
        {
            y6Map.RestoreMap();
            y7Map.RestoreMap();
            y8Map.RestoreMap();
        }
    }

    private static void SetSingleMapConstant(Map? missingMap, Map? connectedMap)
    {
        if (missingMap == null)
        {
            Helper.PrintToLog("Quidditich or Black Lake Map missing from the Dictionary");
            return;
        }
        if (connectedMap != null)
        {
            missingMap.UpdateEntrance(connectedMap.EntranceConstant);
            missingMap.UpdateMap(connectedMap.MapConstant);
        }
        else
        {
            missingMap.RestoreMap();
        }
    }

    /*
    In Year 5, the game will warp you back to Hogwarts instead of having you walk back.
    This essentially locks you out of London through Quad until you have diffindo.
    To prevent all of these items from being locked behind diffindo, we clear out this warp so the player has to walk back.
    */
    public static unsafe void ClearReturnToHogwartsLocation()
    {
        if (!WarpAvailable)
        {
            Helper.PrintToLog("[Hub] Return warp to Hogwarts: game object unavailable, skipped.");
            return;
        }
        byte* warp = SecondPointerWarp;
        if (warp == null)
            return;

        byte* entrancePTR = warp + Off.WarpHogwartsEntrance;
        for (int i = 0; i < 0x40; i++)
        {
            byte* ptr = entrancePTR + i;
            *ptr = 0;
        }
    }

    /*
    In The Seven Harrys, the game ensures you can't return to leaky cauldron unless you unlock apparition by completing the level in story mode.
    If you try, it will warp you back to Inside the Burrow instead.
    To get around this since this isn't applicable for the Archi, we revert the value in that address back to The Leaky Cauldron.
    To note: you can use this to warp back to any map, however, the game still thinks you are in a level if it isn't to leaky so that causes some issues.
    */
    public static unsafe void FixReturnToLeakyCauldron()
    {
        if (!WarpAvailable)
        {
            Helper.PrintToLog("[Hub] Return to Leaky Cauldron: game object unavailable, skipped.");
            return;
        }
        byte* warp = SecondPointerWarp;
        if (warp == null)
            return;

        byte* returnToLeakyPTR = warp + Off.WarpReturnMap;
        byte year = (byte)(Mod.GameInstance!.PrevLevelID + 0x4);
        if (year < 5 || year > 8)
        {
            Helper.PrintToLog($"Could not get the proper year to return to. Year: {year}");
            return;
        }
        string hubName = $"{year}HubLeakyCauldron";
        Helper.PrintToLog($"Return to Leaky address: 0x{(nuint)returnToLeakyPTR:X}, year: {year}");
        HintSystem.WriteTextToMemory(hubName, (nuint)returnToLeakyPTR);
    }

    /*
    Years 6-7 first ghost path is into a level that we skip in the archi.
    Year 8 also only has levels and doesn't have any hub tasks
    This helper function marks those levels as completed.
    */
    public static unsafe void CompleteStartingGhostLevels()
    {
        byte* ghostPathBase = GhostPathBaseAddress;
        if (ghostPathBase == null)
        {
            Helper.PrintToLog("[Hub] Ghost path address is null; cannot complete starting ghost levels.");
            return;
        }

        byte* y6GhostPtr = ghostPathBase + 0x34;
        byte* y7GhostPtr = ghostPathBase + 0x48;
        byte* y8GhostPtr = ghostPathBase + 0x5C;

        const byte CompletedBit = 1 << 1;
        const byte YearCompleteMask = 0x7E;

        if ((*y6GhostPtr & CompletedBit) == 0)
            *y6GhostPtr |= CompletedBit;

        if ((*y7GhostPtr & CompletedBit) == 0)
            *y7GhostPtr |= CompletedBit;

        if (*y8GhostPtr != YearCompleteMask)
            *y8GhostPtr = YearCompleteMask;
    }

    /*
    This helper function is used to handle updating the Hub Ghost tasks.
    The ghost task updates upon level completion, lesson completion, among other things.
    We have turned off the vanilla treatment and updated it to match our own functionality.
    This includes sending archi locations, marking level tasks as complete, or nothing.
    */
    public static unsafe void HandleGhostPaths(nint eax, int edx)
    {
        // Helper.PrintToLog("Handling Ghost Paths");
        ushort dx = (ushort)(edx & 0xFFFF); // Game only writes dx to this address, converting for safety
        // Helper.PrintToLog($"eax: 0x{eax:X}, edx: 0x{edx:X}, dx: 0x{dx:X}");

        byte* ghostPathBase = GhostPathBaseAddress;
        if (ghostPathBase == null)
        {
            Helper.PrintToLog("[Hub] Ghost path address is null; cannot handle ghost path update.");
            return;
        }

        byte* y5GhostPtr = ghostPathBase + 0x20;
        byte* y5GhostPtr2 = ghostPathBase + 0x21;
        byte* y6GhostPtr = ghostPathBase + 0x34;
        byte* y6GhostPtr2 = ghostPathBase + 0x35;
        byte* y7GhostPtr = ghostPathBase + 0x48;

        // Handle Y5 Ghost Tasks
        if (eax == (nint)y5GhostPtr)
        {
            switch (dx)
            {
                case 0x2: // Arrive at Hogwarts Y5
                    *y5GhostPtr |= 1 << 1; // Mark Arrive at Hogwarts Complete
                    if (Mod.LHP2_AP!.IsLocationChecked(1006))
                    {
                        break;
                    }
                    Game.CheckAndReportLocation(1006);
                    break;
                case 0x4: // DADA Banned Lesson
                    *y5GhostPtr |= 1 << 2; // Mark DADA Banned Complete
                    if (Mod.LHP2_AP!.IsLocationChecked(1007) && Mod.LHP2_AP!.IsLocationChecked(995) &&
                    Mod.LHP2_AP!.IsLocationChecked(996) && Mod.LHP2_AP!.IsLocationChecked(997) &&
                    Mod.LHP2_AP!.IsLocationChecked(999))
                    {
                        break;
                    }
                    Game.CheckAndReportLocation(1007);
                    Game.CheckAndReportLocation(995); // Pets
                    Game.CheckAndReportLocation(996); // Invisibility Cloak
                    Game.CheckAndReportLocation(997); // Avada Kedavra
                    Game.CheckAndReportLocation(999); // Lumos
                    break;
                case 0x8: // Thestral Forest Lesson
                    *y5GhostPtr |= 1 << 3; // Mark Thestral Forest Complete
                    *y5GhostPtr |= 1 << 4; // Mark Dumbledore's Army Story Complete
                    if (Mod.LHP2_AP!.IsLocationChecked(1008))
                    {
                        break;
                    }
                    Game.CheckAndReportLocation(1008);
                    break;
                case 0x20: // Dueling Lesson
                    *y5GhostPtr |= 1 << 5; // Mark Dueling Complete
                    *y5GhostPtr |= 1 << 6; // Mark Focus! Story Complete
                    if (Mod.LHP2_AP!.IsLocationChecked(1009))
                    {
                        break;
                    }
                    Game.CheckAndReportLocation(1009);
                    break;
                case 0x80: // Diffindo Lesson
                    *y5GhostPtr |= 1 << 7; // Mark Diffindo Complete
                    *y5GhostPtr2 |= 1 << 0; // Mark Kreacher Discomfort Story Complete
                    if (Mod.LHP2_AP!.IsLocationChecked(1010))
                    {
                        break;
                    }
                    Game.CheckAndReportLocation(1010);
                    break;
                case 0x200: // Patroneous Lesson
                    *y5GhostPtr2 |= 1 << 1; // Mark Patronus Complete
                    if (Mod.LHP2_AP!.IsLocationChecked(1011))
                    {
                        break;
                    }
                    Game.CheckAndReportLocation(1011);
                    break;
                case 0x400: // Befriend Grawp Lesson
                    *y5GhostPtr2 |= 1 << 2; // Mark Befriend Grawp
                    if (Mod.LHP2_AP!.IsLocationChecked(1012))
                    {
                        break;
                    }
                    Game.CheckAndReportLocation(1012);
                    break;
                case 0x800: // Snape's Worst Memory
                    *y5GhostPtr2 |= 1 << 3; // Mark Snape's Worst Memory Story Complete
                    if (Mod.LHP2_AP!.IsLocationChecked(1013))
                    {
                        break;
                    }
                    Game.CheckAndReportLocation(1013);
                    break;
                case 0x1000: // OWLs Lesson
                    *y5GhostPtr2 |= 1 << 4; // Mark OWLs Complete
                    if (Mod.LHP2_AP!.IsLocationChecked(1014))
                    {
                        break;
                    }
                    Game.CheckAndReportLocation(1014);
                    // Game doesn't open WW Courtyard if these 2 are marked complete. We handle this upon map update after the fact
                    // *y5GhostPtr2 |= 1 << 5; // Mark A Giant Viruoso Story Complete
                    // *y5GhostPtr2 |= 1 << 6; // Mark A Veiled Threat Story Complete
                    Game.CheckAndReportLocation(1015); // Send Y5 Story Complete
                    break;
                default:
                    Helper.PrintToLog($"Y5 Level Beaten, doing nothing: 0x{dx:X}");
                    break;
            }
        }
        // Handle Y6 Ghost Tasks
        else if (eax == (nint)y6GhostPtr)
        {
            switch (dx)
            {
                case 0x4: // Specs Lesson
                    *y6GhostPtr |= 1 << 2; // Mark Specs Complete
                    if (Mod.LHP2_AP!.IsLocationChecked(1016))
                    {
                        break;
                    }
                    Game.CheckAndReportLocation(1016);
                    break;
                case 0x8: // Arrive at Hogwarts Y6
                    *y6GhostPtr |= 1 << 3; // Mark Arrive at Hogwarts Complete
                    if (Mod.LHP2_AP!.IsLocationChecked(1017))
                    {
                        break;
                    }
                    Game.CheckAndReportLocation(1017);
                    break;
                case 0x10: // Draught of Living Death Lesson
                    *y6GhostPtr |= 1 << 4; // Mark Draught of Living Death Complete
                    if (Mod.LHP2_AP!.IsLocationChecked(1018))
                    {
                        break;
                    }
                    Game.CheckAndReportLocation(1018);
                    break;
                case 0x20: // Dumbledore's First Lesson
                    *y6GhostPtr |= 1 << 5; // Mark Dumbledore's First Lesson Complete
                    *y6GhostPtr |= 1 << 6; // Mark Just Desserts Story Complete
                    if (Mod.LHP2_AP!.IsLocationChecked(1019))
                    {
                        break;
                    }
                    Game.CheckAndReportLocation(1019);
                    break;
                case 0x80: // Aguamenti Lesson
                    *y6GhostPtr |= 1 << 7; // Mark Aguamenti Lesson Complete
                    *y6GhostPtr2 |= 1 << 0; // Mark A Not So Merry Christmas Story Complete
                    if (Mod.LHP2_AP!.IsLocationChecked(1020))
                    {
                        break;
                    }
                    Game.CheckAndReportLocation(1020);
                    break;
                case 0x200: // Reducto Lesson
                    *y6GhostPtr2 |= 1 << 1; // Mark Reducto Lesson Complete
                    if (Mod.LHP2_AP!.IsLocationChecked(1021))
                    {
                        break;
                    }
                    Game.CheckAndReportLocation(1021);
                    break;
                case 0x400: // Dumledore's Second Lesson
                    *y6GhostPtr2 |= 1 << 2; // Mark Dumledore's Second Lesson Complete
                    *y6GhostPtr2 |= 1 << 3; // Mark Love Hurts Story Complete
                    *y6GhostPtr2 |= 1 << 4; // Mark Felix Felicis Story Complete
                    *y6GhostPtr2 |= 1 << 5; // Mark The Horcrux and The Hand Story Complete
                    if (Mod.LHP2_AP!.SlotDataInstance!.EndGoal == 0)
                        LevelHandler.CheckEndOfLevelHint(1022); // Create the horcrux hint
                    Game.CheckAndReportLocation(1022); // Send Dumbledore's Second Lesson
                    Game.CheckAndReportLocation(1023); // Send Y6 Story Complete
                    break;
                default:
                    Helper.PrintToLog($"Y6 Level Beaten, doing nothing: 0x{dx:X}");
                    break;
            }
        }
        // Handle Y7 Ghost Tasks
        else if (eax == (nint)y7GhostPtr)
        {
            if (dx == 4) // Cafe Fight
            {
                *y7GhostPtr = 254; // Mark all Y7 Ghost Paths as Complete
                if (Mod.LHP2_AP!.IsLocationChecked(1027))
                {
                    return;
                }
                Game.CheckAndReportLocation(1027);
            }
            else
            {
                Helper.PrintToLog($"Y7 Level Beaten, doing nothing with eax: 0x{eax:X} and dx: 0x{dx:X}");
            }

        }
        else
        {
            Helper.PrintToLog($"Y8 Level Beaten, doing nothing with eax: 0x{eax:X} and dx: 0x{dx:X}");
        }
    }

    // These null addresses don't have a fixed pointer (the saved data is a unordered collection). We handle this by doing a byte search over the collection.
    private static unsafe byte* leaky2LondonAddress = null;
    private static unsafe byte* hogsPathAddress = null;
    private static unsafe byte* wildernessAddress = null;
    private static unsafe byte* quadAddress = null;
    private static unsafe byte* hogsStatAddress = null;
    private static unsafe byte* classLobbyAddress = null;
    private static unsafe byte* kingsCrossAddress = null;
    private static unsafe byte* foyerAddress = null;
    private static unsafe byte* mainCorridorAddress = null;

    /*
    Because we are skipping levels and allowing time travel, there are certain things that break in hub maps.
    The downside is it requires a map reload to take effect. 
    As such, we call these functions when the player is timing travelling/fast travelling.
    This function will do a byte search through the maps in the collection to get the .
    There are several downsides to this method (i.e. the save file info isn't written until the player enters that map at least once). 
    We can write the flags to the memory container, but like in the case of wilderness, it can be a large memory write.
    */
    public static unsafe void AdjustHubMaps(int year)
    {
        if (!MapFlagsAvailable)
        {
            Helper.PrintToLog("[Hub] Map flag fixes skipped: map flags container not resolved.");
            return;
        }
        byte* ghostPathBase = GhostPathBaseAddress;
        if (ghostPathBase == null)
        {
            Helper.PrintToLog("[Hub] Map flag fixes skipped: ghost path address is null.");
            return;
        }

        leaky2LondonAddress = GetHubMapAddress("HubLeakyCauldron", 0xB7B); // Leaky2London Loading Zone
        hogsPathAddress = GetHubMapAddress("HogsApproach", 0); // HogPath2Courtyard Loading Zone
        quadAddress = GetHubMapAddress("Quad", 0); // Quad
        hogsStatAddress = GetHubMapAddress("HogsStation", 0); //HogsStation
        classLobbyAddress = GetHubMapAddress("ClassLobby", 0x1318); // Class Lobby
        kingsCrossAddress = GetHubMapAddress("KingsCross", 0x7B); // King's Cross
        foyerAddress = GetHubMapAddress("Foyer", 0); // Foyer
        mainCorridorAddress = GetHubMapAddress("MainCorridor", 0); // Main Corridor
        byte* y5GhostPtr = ghostPathBase + 0x21;
        byte* y6GhostPtr = ghostPathBase + 0x34;
        byte* y6GhostPtr2 = ghostPathBase + 0x35;

        AdjustLeakyCauldron();
        AdjustHogsPath();
        CompleteStartingGhostLevels();
        AdjustFoyer();
        // If applicable, update Quad so tokens spawn
        if (year == 7 || year == 8)
        {
            AdjustQuad();
        }
        // Adjust Hogsmeade Station if the player enters it and the suitcases are still blocking the exit in other years
        if (year != 6 && (!Mod.LHP2_AP!.IsLocationChecked(1016) || (*y6GhostPtr & (1 << 2)) == 0))
        {
            AdjustHogsStat();
        }
        // Adjust the Y5 Charms loading zone if the player hasn't completed reducto (so they can enter diffindo again if needed)
        if (year != 6 && (!Mod.LHP2_AP!.IsLocationChecked(1021) || (*y6GhostPtr2 & (1 << 0)) == 0))
        {
            AdjustClassLobby();
        }
        // Add the train back since it isn't there in Y7
        if (year != 7)
        {
            AdjustKingsCross();
        }

        AdjustMainCorridor(year, y5GhostPtr);

        if (year == 7 || year == 8)
        {
            AdjustWilderness();
        }

    }

    // Helper function to handle the Weasley lesson loading zone and the courtyard doors in the Main Corridor
    private static unsafe void AdjustMainCorridor(int year, byte* y5GhostPtr)
    {
        if (IsMapSaveUnavailable(mainCorridorAddress))
        {
            Helper.PrintToLog("Main Corridor Save info hasn't been written yet.");
            return;
        }

        byte* weasleyLessonLoadingZone = mainCorridorAddress + 0x149D;

        // Ensure Weasley Lesson loading zone isn't active
        if (year != 5)
        {
            *weasleyLessonLoadingZone &= unchecked((byte)~(1 << 0));
        }

        // Reactivate WWW Lesson loading zone if needed
        if (year == 5 && (*y5GhostPtr & (1 << 6)) == 0 && (*y5GhostPtr & (1 << 3)) != 0)
        {
            *weasleyLessonLoadingZone |= 1 << 0;
        }

        // Failsafe to ensure that the door to courtyard opens
        if ((*y5GhostPtr & (1 << 6)) != 0)
        {
            Helper.PrintToLog("Ensuring Weasley Courtyard is Open");
            byte* courtyardFlags = mainCorridorAddress + 0x7D; // Object 1 open/close
            *courtyardFlags = 82;
            courtyardFlags += 2; // Object 1 position
            *courtyardFlags = 56;
            courtyardFlags += 5; // Object 2 open/close
            *courtyardFlags = 82;
            courtyardFlags += 2; // Object 2 position
            *courtyardFlags = 56;
            courtyardFlags += 5; // Object 3 open/close
            *courtyardFlags = 81;
            courtyardFlags += 2; // Object 3 position
            *courtyardFlags = 56;
            courtyardFlags += 5; // Object 4 open/close
            *courtyardFlags = 81;
            courtyardFlags += 2; // Object 4 position
            *courtyardFlags = 56;
        }
    }

    // Helper function to ensure that First Level loading zones aren't active in Leaky Cauldron
    private static unsafe void AdjustLeakyCauldron()
    {
        if (IsMapSaveUnavailable(leaky2LondonAddress))
        {
            Helper.PrintToLog("Leaky Cauldron Save info hasn't been written yet.");
            return;
        }
        Helper.PrintToLog($"Turning Off Leaky Cutscenes: Address is 0x{(nuint)leaky2LondonAddress:X}");
        *leaky2LondonAddress |= 1 << 0; // Ensure Normal Loading Zones are on
        *leaky2LondonAddress |= 1 << 1; // Ensure Normal Loading Zones are on

        *leaky2LondonAddress &= unchecked((byte)~(1 << 2)); // Clear Out of Retirement Cutscene
        *leaky2LondonAddress &= unchecked((byte)~(1 << 3)); // Clear Seven Harrys Cutscene

        byte* leaky2LondonAddress2 = leaky2LondonAddress + 0x2;
        Helper.PrintToLog($"Address of second Leaky Cauldron flag is 0x{(nuint)leaky2LondonAddress2:X}");
        *leaky2LondonAddress2 &= unchecked((byte)~(1 << 4)); // Clear Thief's Downfall Cutscene
    }

    // Helper function to ensure that Y5/6 Hogwarts Intro Cutscenes don't carry over and that HogsPath opens up
    // TODO: find the objects that make up the gate lock so we don't have a floating lock
    private static unsafe void AdjustHogsPath()
    {
        if (IsMapSaveUnavailable(hogsPathAddress))
        {
            Helper.PrintToLog("HogsPath Save info hasn't been written yet.");
            return;
        }
        hogsPathAddress += 0xA2; //Move Flag to Gate 1
        *hogsPathAddress = 4;
        hogsPathAddress += 0x1; // Move Flag to Gate 1 part 2
        *hogsPathAddress |= 1 << 4;
        *hogsPathAddress |= 1 << 5;
        hogsPathAddress += 0xD; // Move Flag to Gate 2 part 1
        *hogsPathAddress = 4;
        hogsPathAddress += 0x1; // Move Flag to Gate 2 part 2
        *hogsPathAddress |= 1 << 4;
        *hogsPathAddress |= 1 << 5;
        hogsPathAddress += 0x19DF; // Adjust to the correct address for the loading zone flags
        Helper.PrintToLog($"Updating HogsPath Flags; Address is 0x{(nuint)hogsPathAddress:X}");
        *hogsPathAddress &= unchecked((byte)~(1 << 5)); // Clear Y5 Hogs Intro Cutscene
        *hogsPathAddress |= 1 << 7; // Clear Y6 Hogs Intro Cutscene (Note that this one is inverted logic in-game)
        hogsPathAddress -= 0x359; // Adjust to open hogsmeade
        Helper.PrintToLog($"Adjusted HogsPath Address to 0x{(nuint)hogsPathAddress:X}");
        *hogsPathAddress |= 1 << 2; // Open the gate to Hogsmeade
    }

    // Helper function to remove the invisible walls in the wilderness and make sure the Xeno token spawns
    // Leaving the invisible wall code for now in case something goes wrong
    public static unsafe void AdjustWilderness()
    {
        if (!MapFlagsAvailable)
        {
            Helper.PrintToLog("[Hub] Wilderness fix skipped: map flags container not resolved.");
            return;
        }
        wildernessAddress = GetHubMapAddress("ForestHub", 0); // Wilderness
        if (IsMapSaveUnavailable(wildernessAddress))
        {
            Helper.PrintToLog("Wilderness Save info hasn't been written yet.");
            return;
        }
        Helper.PrintToLog("Updating Wilderness Flags");

        byte* invisibleWallFlag = wildernessAddress + 0x2905;
        Helper.PrintToLog($"Address of Wilderness Invisible Wall Flag is 0x{(nuint)invisibleWallFlag:X}");
        *invisibleWallFlag &= unchecked((byte)~(1 << 2)); // Turn off the invisible wall by the rock pile
        invisibleWallFlag += 0x03;
        *invisibleWallFlag &= unchecked((byte)~(1 << 6)); // Turn off the invisible wall by the snowman
        invisibleWallFlag += 0x16;
        *invisibleWallFlag &= unchecked((byte)~(1 << 2)); // Turn off the invisible wall by the wrecking ball  
        invisibleWallFlag += 0x03;
        *invisibleWallFlag &= unchecked((byte)~(1 << 6)); // Turn off the invisible wall by the Lake  

        byte* xenoTokenFlag = wildernessAddress + 0x2D8F;
        Helper.PrintToLog($"Address of Wilderness Xenophilius Token Flag is 0x{(nuint)xenoTokenFlag:X}");
        *xenoTokenFlag |= 1 << 3; // Ensure the Xenophilius token spawns
        xenoTokenFlag -= 0x12;
        *xenoTokenFlag |= 1 << 3; // Ensure the Token has a hitbox
    }

    // Helper function to ensure that McGonagall token spawns
    private static unsafe void AdjustQuad()
    {
        if (IsMapSaveUnavailable(quadAddress))
        {
            Helper.PrintToLog("Quad Save info hasn't been written yet.");
            return;
        }
        Helper.PrintToLog($"Updating Quad Flags; Address is 0x{(nuint)quadAddress:X}");
        byte* mcgBlackFlag = quadAddress + 0x20B6;
        Helper.PrintToLog($"Address of Quad McGonagall Flag is 0x{(nuint)mcgBlackFlag:X}");
        *mcgBlackFlag |= 1 << 1; // Ensure the Token is spawned
        mcgBlackFlag += 0x1A;
        *mcgBlackFlag |= 1 << 1; // Ensure the Token has a hitbox
    }

    // Helper function to remove the suitcases and invisible wall from Hogsmeade station if needed
    private static unsafe void AdjustHogsStat()
    {
        if (IsMapSaveUnavailable(hogsStatAddress))
        {
            Helper.PrintToLog("Hogs Station Save info hasn't been written yet.");
            return;
        }
        Helper.PrintToLog($"Updating Hogs Station Flags. Address is 0x{(nuint)hogsStatAddress:X}");
        hogsStatAddress += 0xA3;
        Helper.PrintToLog($"First Hogs Station Flag Address is 0x{(nuint)hogsStatAddress:X}");
        *hogsStatAddress = 82; // Suitcase 1
        hogsStatAddress += 7;
        *hogsStatAddress = 82; // Suitcase 2
        hogsStatAddress += 7;
        *hogsStatAddress = 82; // Suitcase 3
        hogsStatAddress += 7;
        *hogsStatAddress = 64; // Invisible wall 1 (side wall)
        hogsStatAddress += 7;
        *hogsStatAddress = 64; // Invisible wall 2 (front wall)
        hogsStatAddress += 5;
        *hogsStatAddress = 225; // Small Suitcase 1
        hogsStatAddress += 31;
        *hogsStatAddress = 225; // Small Suitcase 2
        hogsStatAddress += 31;
        *hogsStatAddress = 225; // Small Suitcase 3
        hogsStatAddress += 47;
        *hogsStatAddress &= unchecked((byte)~(1 << 2)); // Suitcase 4
        hogsStatAddress += 3;
        *hogsStatAddress &= unchecked((byte)~(1 << 6)); // Suitcase 5
        hogsStatAddress += 2;
        *hogsStatAddress &= unchecked((byte)~(1 << 2)); // Suitcase 6
    }

    // Helper function to ensure that the player can enter into diffindo lesson before reducto lesson
    private static unsafe void AdjustClassLobby()
    {
        if (IsMapSaveUnavailable(classLobbyAddress))
        {
            Helper.PrintToLog("Class Lobby Save info hasn't been written yet.");
            return;
        }

        *classLobbyAddress &= unchecked((byte)~(1 << 6)); // Clear out being forced into reducto lesson
    }

    // Helper function to add back the train
    private static unsafe void AdjustKingsCross()
    {
        if (IsMapSaveUnavailable(kingsCrossAddress))
        {
            Helper.PrintToLog("Kings Cross Save info hasn't been written yet.");
            return;
        }
        Helper.PrintToLog($"Updating Kings Cross Flags. Address is 0x{(nuint)kingsCrossAddress:X}");

        for (int i = 0; i < 7; i++)
        {
            *kingsCrossAddress |= 1 << 6; // Bit 6 makes each compartment visible
            kingsCrossAddress += 0x7; // Adjust the address to each train compartment
        }
        kingsCrossAddress += 0x521;
        *kingsCrossAddress = 255; // Resets the train position after using it
        kingsCrossAddress += 0x8;
        *kingsCrossAddress = 255; // Makes the train move when using it
        kingsCrossAddress += 0x202;
        *kingsCrossAddress = 255; // Make the train appear in all years but 7
    }

    // Helper function to open the lower foyer door & to open the door to Great Hall Lobby
    private static unsafe void AdjustFoyer()
    {
        if (IsMapSaveUnavailable(foyerAddress))
        {
            Helper.PrintToLog("Foyer Address Save Info hasn't been written yet.");
            return;
        }
        Helper.PrintToLog($"Updating Foyer Flags. Address is 0x{(nuint)foyerAddress:X}");

        // Open the lower foyer door
        // Adjust the first wall's 4 flags
        byte* foyerDoorAddress = foyerAddress + 0x86;
        *foyerDoorAddress |= 1 << 5;
        foyerDoorAddress += 1;
        *foyerDoorAddress = 88;
        foyerDoorAddress += 1;
        *foyerDoorAddress = 204;
        foyerDoorAddress += 1;
        *foyerDoorAddress &= unchecked((byte)~(1 << 3));

        //Adjust the second wall's 4 flags
        foyerDoorAddress += 0x4;
        *foyerDoorAddress |= 1 << 5;
        foyerDoorAddress += 1;
        *foyerDoorAddress = 88;
        foyerDoorAddress += 1;
        *foyerDoorAddress = 204;
        foyerDoorAddress += 1;
        *foyerDoorAddress &= unchecked((byte)~(1 << 3));

        //Adjust the third wall's 4 flags
        foyerDoorAddress += 0x4;
        *foyerDoorAddress |= 1 << 5;
        foyerDoorAddress += 1;
        *foyerDoorAddress = 88;
        foyerDoorAddress += 1;
        *foyerDoorAddress = 204;
        foyerDoorAddress += 1;
        *foyerDoorAddress &= unchecked((byte)~(1 << 3));

        // Remove the invisible wall
        foyerDoorAddress += 0x166B;
        *foyerDoorAddress |= 1 << 1;

        // Remove Door to Great Hall
        byte* greatHallDoorAddress = foyerAddress + 0x61;
        *greatHallDoorAddress = 76;
        greatHallDoorAddress += 0x1D0;
        *greatHallDoorAddress = 254;
        greatHallDoorAddress += 1;
        *greatHallDoorAddress |= 1 << 0;
        greatHallDoorAddress += 3;
        *greatHallDoorAddress = 5;
        greatHallDoorAddress += 1;
        *greatHallDoorAddress = 45;
        greatHallDoorAddress += 1;
        *greatHallDoorAddress &= unchecked((byte)~(1 << 6));
        greatHallDoorAddress += 1;
        *greatHallDoorAddress = 192;
        greatHallDoorAddress += 1;
        *greatHallDoorAddress = 84;
        greatHallDoorAddress += 6;
        *greatHallDoorAddress |= 1 << 5;
        greatHallDoorAddress += 1;
        *greatHallDoorAddress = 84;
        greatHallDoorAddress += 5;
        *greatHallDoorAddress &= unchecked((byte)~(1 << 6));
        greatHallDoorAddress += 1;
        *greatHallDoorAddress |= 1 << 5;
        greatHallDoorAddress += 1;
        *greatHallDoorAddress = 84;
        greatHallDoorAddress += 5;
        *greatHallDoorAddress &= unchecked((byte)~(1 << 6));
        greatHallDoorAddress += 1;
        *greatHallDoorAddress |= 1 << 5;
        greatHallDoorAddress += 1;
        *greatHallDoorAddress = 84;
        greatHallDoorAddress += 5;
        *greatHallDoorAddress &= unchecked((byte)~(1 << 6));
        greatHallDoorAddress += 1;
        *greatHallDoorAddress |= 1 << 5;
        greatHallDoorAddress += 1;
        *greatHallDoorAddress = 84;
    }

    // This is the helper function to search the save file container for the address where the wanted map is stored
    // Offsets are measured on 32-bit saves; the 64-bit section header is 8 bytes longer
    private static unsafe byte* GetHubMapAddress(string mapName, int offset)
    {
        byte* mapFlagsBase = MapFlagsBaseAddress;
        if (mapFlagsBase == null)
            return null;

        byte* section = FindSaveSection(mapName);
        if (section == null || section == mapFlagsBase + 0x40)
        {
            return section;
        }
        int headerShift = GameVersion.Is64 ? SectionHeader64 - SectionHeader32 : 0;
        byte* returningAddress = section + headerShift + offset;
        // TODO: Adjust this print statement to be more meaningful
        Helper.PrintToLog($"Map Flags Address for {mapName} is 0x{(nuint)returningAddress:X}");
        return returningAddress;
    }

    // Returns the start of the section header, or the container start if the map isn't saved yet
    private static unsafe byte* FindSaveSection(string mapName)
    {
        const int sectionSize = 300000; // Number of bytes we want to search in the Map container
        byte* mapFlagsBase = MapFlagsBaseAddress;
        if (mapFlagsBase == null)
            return null;

        byte* startingAddress = mapFlagsBase + 0x40;
        byte[] sectionHeader = Encoding.ASCII.GetBytes(mapName); // Map names are ASCII coded in the save file with flags right after

        // We use a nested for loop to search through the container for the map name
        for (int i = 0; i < sectionSize - sectionHeader.Length; i++)
        {
            // Check if the current address matches the section header
            bool isMatch = true;
            for (int j = 0; j < sectionHeader.Length; j++)
            {
                if (*(startingAddress + i + j) != sectionHeader[j])
                {
                    isMatch = false;
                    break;
                }
            }
            if (isMatch)
            {
                return startingAddress + i;
            }
        }
        Helper.PrintToLog($"Map Flags for {mapName} not found");
        return startingAddress;
    }

    // Save sections: 0x20-byte name, total size, data size, then a pointer (8 bytes, aligned, on 64-bit)
    private const int SectionTotalSize = 0x20;
    private const int SectionPointer32 = 0x2C;
    private const int SectionHeader32 = 0x30;
    private const int SectionHeader64 = 0x38;

    // The blocks are 32-bit sections: only the header grows on 64-bit, the data is identical
    private static unsafe int WriteSaveSection(byte* dest, byte[] block)
    {
        if (dest == null)
        {
            Helper.PrintToLog("[Hub] Cannot write save section to a null address.");
            return 0;
        }

        if (!GameVersion.Is64)
        {
            for (int i = 0; i < block.Length; i++)
                dest[i] = block[i];
            return *(int*)(dest + SectionTotalSize);
        }
        for (int i = 0; i < SectionPointer32; i++)
            dest[i] = block[i];
        *(int*)(dest + SectionTotalSize) += SectionHeader64 - SectionHeader32;
        *(uint*)(dest + SectionPointer32) = 0;
        *(ulong*)(dest + SectionHeader32) = BitConverter.ToUInt32(block, SectionPointer32);
        for (int i = SectionHeader32; i < block.Length; i++)
            dest[i + SectionHeader64 - SectionHeader32] = block[i];
        return *(int*)(dest + SectionTotalSize);
    }

    public static unsafe void WriteInitialHubSaveFlags()
    {
        if (!MapFlagsAvailable)
        {
            Helper.PrintToLog("[Hub] Initial hub save flags skipped: map flags container not resolved.");
            return;
        }
        byte* mapFlagsBase = MapFlagsBaseAddress;
        if (mapFlagsBase == null)
        {
            Helper.PrintToLog("[Hub] Initial hub save flags skipped: map flags container is null.");
            return;
        }

        wildernessAddress = GetHubMapAddress("ForestHub", 0);
        byte* knockturnAddress = FindSaveSection("Knockturn");
        if (IsMapSaveUnavailable(wildernessAddress) && IsMapSaveUnavailable(knockturnAddress))
        {
            byte* diagonAddress = FindSaveSection("HubDiagon");
            if (IsMapSaveUnavailable(diagonAddress))
            {
                Helper.PrintToLog("Diagon Save has not been written yet. Returning");
                return;
            }
            // Diagon's own size field: 0xC36 on 32-bit, 0xC3E on 64-bit
            byte* nextSection = diagonAddress + *(int*)(diagonAddress + SectionTotalSize);
            Helper.PrintToLog("Writing Foyer & Forest Hub Flags");
            nextSection += WriteSaveSection(nextSection, SaveDataFlags.FoyerSaveDataFlags);
            WriteSaveSection(nextSection, SaveDataFlags.ForestHubSaveDataFlags);
            Helper.PrintToLog("Foyer & Forest Hub Flags written");
            return;
        }
        Helper.PrintToLog("Wilderness Save has been written. Returning.");
    }

    private static unsafe bool IsMapSaveUnavailable(byte* address)
    {
        byte* mapFlagsBase = MapFlagsBaseAddress;
        return address == null || mapFlagsBase == null || address == mapFlagsBase + 0x40;
    }
}

class Map
{
    public string Name { get; }
    public unsafe ushort* MapConstantAddress { get; }
    public unsafe byte* EntranceConstantAddress { get; }
    public ushort MapConstant { get; }
    public byte EntranceConstant { get; }

    public unsafe Map(string name, ushort* baseMapConstantAddress)
    {
        Name = name;
        MapConstantAddress = baseMapConstantAddress;
        EntranceConstantAddress = (byte*)(baseMapConstantAddress + 2);
        MapConstant = *baseMapConstantAddress;
        EntranceConstant = *EntranceConstantAddress;
    }

    public unsafe void UpdateMap(ushort map)
    {
        *MapConstantAddress = map;
    }

    public unsafe void UpdateEntrance(byte entrance)
    {
        *EntranceConstantAddress = entrance;
    }

    public unsafe void RestoreMap()
    {
        *MapConstantAddress = MapConstant;
        *EntranceConstantAddress = EntranceConstant;
    }
}
