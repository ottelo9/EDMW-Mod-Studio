namespace EDMWMapDesigner.Models;

/// <summary>
/// Start contents of the resources on one map, in percent of what the game would give them.
/// A map without changes stores null, so its identity and its files stay as they were.
/// </summary>
public sealed record ResourceAmounts(int Gold = 100, int Stone = 100, int Wood = 100, int Food = 100)
{
    public const int Step = 25;
    public const int Minimum = 25;
    public const int Maximum = 400;
    public const int ByteLength = 4 * sizeof(ushort);

    public static ResourceAmounts Standard { get; } = new();

    public static bool IsValid(int percent) => percent is >= Minimum and <= Maximum && percent % Step == 0;

    public ResourceAmounts? OrNullWhenStandard() => this == Standard ? null : this;

    public void Validate()
    {
        if (!IsValid(Gold) || !IsValid(Stone) || !IsValid(Wood) || !IsValid(Food))
            throw new InvalidDataException("The project contains an invalid resource amount.");
    }

    // The order is part of the exported payload and is read by native/EDMWAnchored.
    public byte[] ToBytes()
    {
        var bytes = new byte[ByteLength];
        var offset = 0;
        foreach (var percent in new[] { Gold, Stone, Wood, Food })
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), checked((ushort)percent));
            offset += sizeof(ushort);
        }
        return bytes;
    }

    public static ResourceAmounts FromBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != ByteLength) throw new InvalidDataException("The resource amounts have an invalid length.");
        var amounts = new ResourceAmounts(
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes),
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..]),
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]),
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]));
        amounts.Validate();
        return amounts;
    }
}
