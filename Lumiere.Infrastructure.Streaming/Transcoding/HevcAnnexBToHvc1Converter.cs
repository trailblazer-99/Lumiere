using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Lumiere.Infrastructure.Streaming.Transcoding;

/// <summary>
/// Pure-C# helper converting Annex-B HEVC bitstreams (00 00 01 / 00 00 00 01 start codes)
/// into ISO-BMFF hvc1 length-prefixed samples and extracting VPS/SPS/PPS parameter sets
/// for MF_MT_MPEG_SEQUENCE_HEADER (Annex-B formatted parameter sets per Windows Media Foundation contract).
/// </summary>
public static class HevcAnnexBToHvc1Converter
{
    public const int NalTypeVps = 32;
    public const int NalTypeSps = 33;
    public const int NalTypePps = 34;
    public const int NalTypeAud = 35;

    public readonly record struct ConvertedHevcSample(
        byte[] LengthPrefixedData,
        byte[]? AnnexBParameterSets,
        byte[]? Vps,
        byte[]? Sps,
        byte[]? Pps,
        bool ContainsIdrOrCra);

    public static List<ReadOnlyMemory<byte>> SplitAnnexBNalUnits(ReadOnlyMemory<byte> annexB)
    {
        var result = new List<ReadOnlyMemory<byte>>();
        ReadOnlySpan<byte> span = annexB.Span;
        int len = span.Length;
        int i = 0;
        int nalStart = -1;

        while (i < len)
        {
            int scLen = MatchStartCodeLength(span, i);
            if (scLen > 0)
            {
                if (nalStart >= 0 && i > nalStart)
                {
                    result.Add(annexB[nalStart..i]);
                }
                i += scLen;
                nalStart = i;
                continue;
            }
            i++;
        }

        if (nalStart >= 0 && nalStart < len)
        {
            result.Add(annexB[nalStart..len]);
        }

        return result;
    }

    public static int GetHevcNalUnitType(ReadOnlySpan<byte> nal) =>
        nal.Length > 0 ? (nal[0] >> 1) & 0x3F : -1;

    public static ConvertedHevcSample ConvertSample(ReadOnlyMemory<byte> annexB, bool stripParameterSets = true)
    {
        var nals = SplitAnnexBNalUnits(annexB);
        byte[]? vps = null;
        byte[]? sps = null;
        byte[]? pps = null;
        bool isKey = false;

        using var outMs = new MemoryStream(annexB.Length + 16);
        Span<byte> lenPrefix = stackalloc byte[4];

        for (int i = 0; i < nals.Count; i++)
        {
            ReadOnlySpan<byte> nal = nals[i].Span;
            if (nal.Length == 0) continue;

            int nalType = GetHevcNalUnitType(nal);
            if (nalType == NalTypeVps)
            {
                vps = nal.ToArray();
                if (stripParameterSets) continue;
            }
            else if (nalType == NalTypeSps)
            {
                sps = nal.ToArray();
                if (stripParameterSets) continue;
            }
            else if (nalType == NalTypePps)
            {
                pps = nal.ToArray();
                if (stripParameterSets) continue;
            }
            else if (nalType == NalTypeAud && stripParameterSets)
            {
                continue;
            }
            else if (nalType is >= 16 and <= 21) // BLA/IDR/CRA IRAP pictures
            {
                isKey = true;
            }

            BinaryPrimitives.WriteUInt32BigEndian(lenPrefix, (uint)nal.Length);
            outMs.Write(lenPrefix);
            outMs.Write(nal);
        }

        byte[]? paramBlob = null;
        if (vps != null && sps != null && pps != null)
        {
            paramBlob = BuildAnnexBSequenceHeader(vps, sps, pps);
        }

        return new ConvertedHevcSample(outMs.ToArray(), paramBlob, vps, sps, pps, isKey);
    }

    public static byte[] BuildAnnexBSequenceHeader(ReadOnlySpan<byte> vps, ReadOnlySpan<byte> sps, ReadOnlySpan<byte> pps)
    {
        ReadOnlySpan<byte> sc = [0x00, 0x00, 0x00, 0x01];
        byte[] blob = new byte[sc.Length * 3 + vps.Length + sps.Length + pps.Length];
        int offset = 0;
        sc.CopyTo(blob.AsSpan(offset)); offset += sc.Length;
        vps.CopyTo(blob.AsSpan(offset)); offset += vps.Length;
        sc.CopyTo(blob.AsSpan(offset)); offset += sc.Length;
        sps.CopyTo(blob.AsSpan(offset)); offset += sps.Length;
        sc.CopyTo(blob.AsSpan(offset)); offset += sc.Length;
        pps.CopyTo(blob.AsSpan(offset));
        return blob;
    }

    /// <summary>
    /// Strips RBSP emulation-prevention bytes (00 00 03 -> 00 00) from an HEVC NAL payload.
    /// </summary>
    public static byte[] RemoveEmulationPreventionBytes(ReadOnlySpan<byte> nal)
    {
        byte[] dst = new byte[nal.Length];
        int w = 0;
        int zeros = 0;
        for (int i = 0; i < nal.Length; i++)
        {
            byte b = nal[i];
            if (zeros >= 2 && b == 0x03)
            {
                zeros = 0;
                continue;
            }
            dst[w++] = b;
            zeros = b == 0 ? zeros + 1 : 0;
        }
        Array.Resize(ref dst, w);
        return dst;
    }

    /// <summary>
    /// Builds an ISO/IEC 14496-15 HEVCDecoderConfigurationRecord (hvcC payload) from real VPS/SPS/PPS NAL units.
    /// Extracts general_profile_space/tier/idc, compatibility flags, constraint indicator flags, and level_idc from SPS.
    /// </summary>
    public static byte[] BuildHvcC(ReadOnlySpan<byte> vps, ReadOnlySpan<byte> sps, ReadOnlySpan<byte> pps, bool is10Bit = true)
    {
        // Defaults for HEVC Main10 Level 4.0 if SPS is unusually short (e.g. unit test fixtures).
        byte profileByte = is10Bit ? (byte)0x02 : (byte)0x01;
        uint compatFlags = 0x20000000u;
        ulong constraintFlags = 0x900000000000UL;
        byte levelIdc = 120;

        byte[] spsRbsp = RemoveEmulationPreventionBytes(sps);
        // HEVC SPS RBSP: [0..1] NAL hdr, [2] sps_video_parameter_set_id(4b) | max_sub_layers_minus1(3b) | temporal_id_nesting(1b),
        // [3] profile_tier_level byte0 (profile_space(2b)|tier(1b)|profile_idc(5b)), [4..7] compat flags, [8..13] constraint flags, [14] level_idc.
        if (spsRbsp.Length >= 15)
        {
            profileByte = spsRbsp[3];
            compatFlags = BinaryPrimitives.ReadUInt32BigEndian(spsRbsp.AsSpan(4, 4));
            constraintFlags = 0;
            for (int i = 0; i < 6; i++)
            {
                constraintFlags = (constraintFlags << 8) | spsRbsp[8 + i];
            }
            levelIdc = spsRbsp[14];
        }

        using var ms = new MemoryStream(32 + vps.Length + sps.Length + pps.Length);
        ms.WriteByte(1); // configurationVersion
        ms.WriteByte(profileByte);
        Span<byte> tmp4 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(tmp4, compatFlags);
        ms.Write(tmp4);
        for (int shift = 40; shift >= 0; shift -= 8)
        {
            ms.WriteByte((byte)((constraintFlags >> shift) & 0xFF));
        }
        ms.WriteByte(levelIdc);
        ms.WriteByte(0xF0); ms.WriteByte(0x00); // min_spatial_segmentation_idc = 0
        ms.WriteByte(0xFC);                     // parallelismType = 0
        ms.WriteByte(0xFD);                     // chromaFormat = 1 (4:2:0)
        ms.WriteByte((byte)(is10Bit ? 0xFA : 0xF8)); // bitDepthLumaMinus8 (2 for 10-bit, 0 for 8-bit)
        ms.WriteByte((byte)(is10Bit ? 0xFA : 0xF8)); // bitDepthChromaMinus8
        ms.WriteByte(0x00); ms.WriteByte(0x00); // avgFrameRate = 0
        ms.WriteByte(0x0F);                     // constantFrameRate=0, numTemporalLayers=1, temporalIdNested=1, lengthSizeMinusOne=3 (4-byte prefixes)
        ms.WriteByte(3);                        // numOfArrays = 3 (VPS, SPS, PPS)

        WriteArray(ms, NalTypeVps, vps);
        WriteArray(ms, NalTypeSps, sps);
        WriteArray(ms, NalTypePps, pps);
        return ms.ToArray();

        static void WriteArray(MemoryStream target, int nalType, ReadOnlySpan<byte> nal)
        {
            target.WriteByte((byte)(0x80 | (nalType & 0x3F))); // array_completeness = 1
            target.WriteByte(0x00); target.WriteByte(0x01);    // numNalus = 1
            target.WriteByte((byte)(nal.Length >> 8));
            target.WriteByte((byte)(nal.Length & 0xFF));
            target.Write(nal);
        }
    }

    /// <summary>
    /// Builds an ISO-BMFF hvc1 VisualSampleEntry box (hvcC + colr nclx BT.2020 PQ/HLG) for MF_MT_MPEG4_SAMPLE_DESCRIPTION.
    /// </summary>
    public static byte[] BuildHvc1SampleEntry(
        ushort width,
        ushort height,
        ReadOnlySpan<byte> hvcC,
        ushort colorPrimaries = 9,
        ushort transferCharacteristics = 16,
        ushort matrixCoefficients = 9,
        bool fullRange = false,
        string fourCc = "hvc1")
    {
        byte[] colrPayload =
        [
            (byte)'n', (byte)'c', (byte)'l', (byte)'x',
            (byte)(colorPrimaries >> 8), (byte)(colorPrimaries & 0xFF),
            (byte)(transferCharacteristics >> 8), (byte)(transferCharacteristics & 0xFF),
            (byte)(matrixCoefficients >> 8), (byte)(matrixCoefficients & 0xFF),
            fullRange ? (byte)0x80 : (byte)0x00
        ];
        byte[] hvcCBox = BuildBox("hvcC", hvcC);
        byte[] colrBox = BuildBox("colr", colrPayload);

        using var vse = new MemoryStream(78 + hvcCBox.Length + colrBox.Length);
        vse.Write(stackalloc byte[6]);                  // reserved
        vse.Write([0x00, 0x01]);                        // data_reference_index = 1
        vse.Write(stackalloc byte[16]);                 // pre_defined + reserved
        vse.Write([(byte)(width >> 8), (byte)(width & 0xFF), (byte)(height >> 8), (byte)(height & 0xFF)]);
        vse.Write([0x00, 0x48, 0x00, 0x00]);            // horizresolution 72 dpi
        vse.Write([0x00, 0x48, 0x00, 0x00]);            // vertresolution 72 dpi
        vse.Write(stackalloc byte[4]);                  // reserved
        vse.Write([0x00, 0x01]);                        // frame_count = 1
        vse.Write(stackalloc byte[32]);                 // compressorname
        vse.Write([0x00, 0x18, 0xFF, 0xFF]);            // depth = 24, pre_defined = -1
        vse.Write(hvcCBox);
        vse.Write(colrBox);
        return BuildBox(fourCc, vse.ToArray());
    }

    private static byte[] BuildBox(string fourCc, ReadOnlySpan<byte> payload)
    {
        byte[] box = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), (uint)box.Length);
        for (int i = 0; i < 4; i++) box[4 + i] = (byte)fourCc[i];
        payload.CopyTo(box.AsSpan(8));
        return box;
    }

    private static int MatchStartCodeLength(ReadOnlySpan<byte> span, int index)
    {
        if (index + 3 <= span.Length &&
            span[index] == 0 && span[index + 1] == 0 && span[index + 2] == 1)
        {
            return 3;
        }

        if (index + 4 <= span.Length &&
            span[index] == 0 && span[index + 1] == 0 && span[index + 2] == 0 && span[index + 3] == 1)
        {
            return 4;
        }

        return 0;
    }
}
