using Org.BouncyCastle.Math.EC.Rfc8032;
using System;
using System.Buffers.Binary;
using GenOnlineService.Contracts;

namespace GenOnlineService.Realtime;

// Checks a frame the client signed with its match key, the bytes are those of ConnectionManager::buildSignedFrame.
public static class MatchFrameProof
{
    public const int PublicKeySize = 32;
    public const int SignatureSize = 64;
    // "GOS", kind 'F', version 1, match id, user id, slot, frame, command count.
    private const int HeaderSize = 4 + 1 + 8 + 8 + 1 + 4 + 2;
    public const int MaxSignedSize = MatchBridgeRelay.MaxPayload;

    public static bool Verify(byte[] publicKey, long matchId, long userId, int slot, MatchFrameProofRequest? proof)
    {
        if (proof?.Signed is not byte[] signed || proof.Signature is not byte[] signature || publicKey.Length != PublicKeySize
            || signature.Length != SignatureSize || signed.Length < HeaderSize || signed.Length > MaxSignedSize)
            return false;
        ReadOnlySpan<byte> bytes = signed;
        if (bytes[0] != 'G' || bytes[1] != 'O' || bytes[2] != 'S' || bytes[3] != 'F' || bytes[4] != 1
            || BinaryPrimitives.ReadUInt64LittleEndian(bytes[5..]) != (ulong)matchId
            || BinaryPrimitives.ReadInt64LittleEndian(bytes[13..]) != userId
            || bytes[21] != slot
            || BinaryPrimitives.ReadUInt32LittleEndian(bytes[22..]) != proof.Frame)
            return false;
        return Ed25519.Verify(signature, 0, publicKey, 0, signed, 0, signed.Length);
    }
}
