namespace LHP2_Archi_Mod;

public static class Helper
{

    public static unsafe bool IsBitSet(byte* address, int bitIndex)
    {
        return (*address & (1 << bitIndex)) != 0;
    }

    public static unsafe bool IsBitUnset(byte* address, int bitIndex)
    {
        return (*address & (1 << bitIndex)) == 0;
    }

    public static unsafe void SetBit(byte* address, int bitIndex)
    {
        *address |= (byte)(1 << bitIndex);
    }

    public static unsafe void ClearBit(byte* address, int bitIndex)
    {
        *address &= unchecked((byte)~(byte)(1 << bitIndex));
    }

    public static unsafe void SetByte(byte* address, byte bitMask)
    {
        *address = bitMask;
    }

    public static unsafe void ClearByte(byte* address)
    {
        *address = 0;
    }

    public static void PrintToLog(string message)
    {
        Mod.Logger!.WriteLineAsync("[LHP2.archipelago.mod] " + message);
    }
}