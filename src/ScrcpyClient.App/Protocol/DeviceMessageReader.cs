using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace ScrcpyClient.Protocol;

public sealed record DeviceMessage(
    DeviceMessageType Type,
    string? ClipboardText = null,
    ulong AckSequence = 0,
    ushort UhidId = 0,
    byte[]? UhidData = null);

public static class DeviceMessageReader
{
    public static async Task<DeviceMessage?> ReadNextAsync(Stream stream, CancellationToken ct)
    {
        var typeBuf = new byte[1];
        if (!await ReadExactAsync(stream, typeBuf, ct).ConfigureAwait(false))
            return null;

        var type = (DeviceMessageType)typeBuf[0];
        switch (type)
        {
            case DeviceMessageType.Clipboard:
            {
                var lenBuf = new byte[4];
                if (!await ReadExactAsync(stream, lenBuf, ct).ConfigureAwait(false))
                    return null;
                uint len = BinaryPrimitives.ReadUInt32BigEndian(lenBuf);
                if (len > ControlMessageSerializer.MaxMessageSize)
                    throw new InvalidDataException($"Tamanho inválido de clipboard recebido: {len}");
                var textBuf = len == 0 ? [] : new byte[len];
                if (len > 0 && !await ReadExactAsync(stream, textBuf, ct).ConfigureAwait(false))
                    return null;
                var text = Encoding.UTF8.GetString(textBuf);
                return new DeviceMessage(type, ClipboardText: text);
            }
            case DeviceMessageType.AckClipboard:
            {
                var seqBuf = new byte[8];
                if (!await ReadExactAsync(stream, seqBuf, ct).ConfigureAwait(false))
                    return null;
                ulong seq = BinaryPrimitives.ReadUInt64BigEndian(seqBuf);
                return new DeviceMessage(type, AckSequence: seq);
            }
            case DeviceMessageType.UhidOutput:
            {
                var hdrBuf = new byte[4];
                if (!await ReadExactAsync(stream, hdrBuf, ct).ConfigureAwait(false))
                    return null;
                ushort id = BinaryPrimitives.ReadUInt16BigEndian(hdrBuf.AsSpan(0, 2));
                ushort size = BinaryPrimitives.ReadUInt16BigEndian(hdrBuf.AsSpan(2, 2));
                var data = size == 0 ? [] : new byte[size];
                if (size > 0 && !await ReadExactAsync(stream, data, ct).ConfigureAwait(false))
                    return null;
                return new DeviceMessage(type, UhidId: id, UhidData: data);
            }
            default:
                throw new InvalidDataException($"Tipo desconhecido de mensagem do dispositivo: {(byte)type}");
        }
    }

    public static async Task<bool> ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer[offset..], ct).ConfigureAwait(false);
            if (read == 0)
                return false;
            offset += read;
        }
        return true;
    }
}
