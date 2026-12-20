namespace LHP2_Archi_Mod;

public static class Helper
{
    public static unsafe bool IsAddressNull(byte* address)
    {
        return address == null;
    }

    public static bool IsBitIndexValid(int bitIndex)
    {
        return bitIndex <= 7 && bitIndex >= 0;
    }

    public static unsafe bool IsBitSet(byte* address, int bitIndex)
    {
        if (IsAddressNull(address) || !IsBitIndexValid(bitIndex))
            return false;
        return (*address & (1 << bitIndex)) != 0;
    }

    public static unsafe bool IsBitUnset(byte* address, int bitIndex)
    {
        if (IsAddressNull(address) || !IsBitIndexValid(bitIndex))
            return false;
        return (*address & (1 << bitIndex)) == 0;
    }

    public static unsafe void SetBit(byte* address, int bitIndex)
    {
        if (IsAddressNull(address) || !IsBitIndexValid(bitIndex))
            return;
        *address |= (byte)(1 << bitIndex);
    }

    public static unsafe void ClearBit(byte* address, int bitIndex)
    {
        if (IsAddressNull(address) || !IsBitIndexValid(bitIndex))
            return;
        *address &= unchecked((byte)~(byte)(1 << bitIndex));
    }

    public static unsafe void SetByte(byte* address, byte bitMask)
    {
        if (IsAddressNull(address))
            return;
        *address = bitMask;
    }

    public static unsafe void ClearByte(byte* address)
    {
        if (IsAddressNull(address))
            return;
        *address = 0;
    }

    public static void PrintToLog(string message)
    {
        Mod.Logger!.WriteLineAsync("[LHP2.archipelago.mod] " + message);
    }
}