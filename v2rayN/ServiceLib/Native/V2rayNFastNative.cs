using System.Buffers;
using System.Buffers.Binary;

namespace ServiceLib.Native;

internal readonly record struct SubscriptionPreprocessResult(
    bool HasInnerUri,
    int ShareSchemeCount,
    string[] Lines);

/// <summary>
/// AOT-safe P/Invoke bridge to the optional <c>v2rayn_fast</c> Rust native accelerator.
/// Falls back transparently to pure C# when disabled via <c>FAST_ANYTHING_DISABLE=1</c> /
/// <c>V2RAYN_FAST_DISABLE=1</c>, during equivalence testing via <see cref="ForceFallbackForTesting"/>,
/// or on platforms where the native library is absent (e.g. loong64, riscv64, ppc64le, win-x86).
/// </summary>
internal static unsafe partial class V2rayNFastNative
{
    private const string LibName = "v2rayn_fast";
    private const int StatusOk = 0;

    private static readonly bool s_disabledByEnv;
    private static readonly IntPtr s_handle;

    /// <summary>
    /// Per-async-flow switch allowing unit tests to verify pure-C# fallback side-by-side with native Rust.
    /// </summary>
    internal static readonly AsyncLocal<bool> ForceFallbackForTesting = new();

    static V2rayNFastNative()
    {
        s_disabledByEnv = IsTruthyEnv("FAST_ANYTHING_DISABLE") || IsTruthyEnv("V2RAYN_FAST_DISABLE");
        s_handle = s_disabledByEnv ? IntPtr.Zero : TryLoadOnce();
        NativeLibrary.SetDllImportResolver(
            typeof(V2rayNFastNative).Assembly,
            static (libraryName, _, _) =>
                string.Equals(libraryName, LibName, StringComparison.Ordinal) ? s_handle : IntPtr.Zero);
    }

    internal static bool IsNativeLoaded => s_handle != IntPtr.Zero;

    internal static bool IsAvailable =>
        s_handle != IntPtr.Zero && !s_disabledByEnv && !ForceFallbackForTesting.Value;

    private static bool IsTruthyEnv(string name)
    {
        var val = Environment.GetEnvironmentVariable(name);
        return string.Equals(val, "1", StringComparison.OrdinalIgnoreCase)
               || string.Equals(val, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static IntPtr TryLoadOnce()
    {
        var archSuffix = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => null,
        };
        if (archSuffix is null)
        {
            return IntPtr.Zero;
        }

        string osPrefix;
        string fileName;
        if (OperatingSystem.IsWindows())
        {
            osPrefix = "win";
            fileName = "v2rayn_fast.dll";
        }
        else if (OperatingSystem.IsMacOS())
        {
            osPrefix = "osx";
            fileName = "libv2rayn_fast.dylib";
        }
        else
        {
            osPrefix = "linux";
            fileName = "libv2rayn_fast.so";
        }

        var baseDir = AppContext.BaseDirectory;
        if (!string.IsNullOrEmpty(baseDir))
        {
            var directPath = Path.Combine(baseDir, fileName);
            if (File.Exists(directPath) && NativeLibrary.TryLoad(directPath, out var directHandle))
            {
                return directHandle;
            }

            var currentRid = RuntimeInformation.RuntimeIdentifier;
            if (!string.IsNullOrEmpty(currentRid))
            {
                var ridPath = Path.Combine(baseDir, "runtimes", currentRid, "native", fileName);
                if (File.Exists(ridPath) && NativeLibrary.TryLoad(ridPath, out var ridHandle))
                {
                    return ridHandle;
                }
            }

            var portableRid = $"{osPrefix}-{archSuffix}";
            var portablePath = Path.Combine(baseDir, "runtimes", portableRid, "native", fileName);
            if (File.Exists(portablePath) && NativeLibrary.TryLoad(portablePath, out var portableHandle))
            {
                return portableHandle;
            }
        }

        return NativeLibrary.TryLoad(
            LibName,
            typeof(V2rayNFastNative).Assembly,
            DllImportSearchPath.ApplicationDirectory,
            out var fallbackHandle)
            ? fallbackHandle
            : IntPtr.Zero;
    }

    [LibraryImport(LibName)]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static partial int v2rayn_fast_preprocess_subscription(
        byte* input,
        nuint len,
        uint dedupLines,
        byte** outPtr,
        nuint* outLen);

    [LibraryImport(LibName)]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static partial int v2rayn_fast_patch_clash_yaml(
        byte* yamlPtr,
        nuint yamlLen,
        byte* specPtr,
        nuint specLen,
        byte** outPtr,
        nuint* outLen);

    [LibraryImport(LibName)]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static partial int v2rayn_fast_classify_patterns_batch(
        byte* patternsPtr,
        nuint patternsLen,
        byte* remarksPtr,
        nuint remarksLen,
        byte** outPtr,
        nuint* outLen);

    [LibraryImport(LibName)]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static partial int v2rayn_fast_filter_lines_batch(
        byte* patPtr,
        nuint patLen,
        byte* framedPtr,
        nuint framedLen,
        byte** outPtr,
        nuint* outLen);

    [LibraryImport(LibName)]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static partial void v2rayn_fast_free(byte* ptr, nuint len);

    internal static bool TryPreprocessSubscription(
        string strData,
        bool dedupLines,
        out SubscriptionPreprocessResult result)
    {
        result = default;
        if (!IsAvailable || string.IsNullOrEmpty(strData))
        {
            return false;
        }

        var inByteLen = Encoding.UTF8.GetByteCount(strData);
        var rented = ArrayPool<byte>.Shared.Rent(inByteLen);
        byte* outPtr = null;
        nuint outLen = 0;

        try
        {
            var written = Encoding.UTF8.GetBytes(strData.AsSpan(), rented.AsSpan(0, inByteLen));
            int status;
            fixed (byte* pIn = rented)
            {
                status = v2rayn_fast_preprocess_subscription(
                    pIn,
                    (nuint)written,
                    dedupLines ? 1u : 0u,
                    &outPtr,
                    &outLen);
            }

            if (status != StatusOk || outPtr == null || outLen < 9 || outLen > (nuint)int.MaxValue)
            {
                return false;
            }

            var span = new ReadOnlySpan<byte>(outPtr, (int)outLen);
            var hasInnerUri = span[0] != 0;
            var shareCount = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(1, 4));
            var lineCount = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(5, 4));
            if (shareCount > int.MaxValue || lineCount > (uint)((span.Length - 9) / 4))
            {
                return false;
            }

            var lines = lineCount == 0 ? [] : new string[(int)lineCount];
            var cursor = 9;
            for (var i = 0; i < lines.Length; i++)
            {
                if (cursor > span.Length - 4)
                {
                    return false;
                }
                var len = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(cursor, 4));
                cursor += 4;
                if (len > (uint)(span.Length - cursor))
                {
                    return false;
                }
                lines[i] = len == 0
                    ? string.Empty
                    : Encoding.UTF8.GetString(span.Slice(cursor, (int)len));
                cursor += (int)len;
            }

            if (cursor != span.Length)
            {
                return false;
            }

            result = new SubscriptionPreprocessResult(hasInnerUri, (int)shareCount, lines);
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
            if (outPtr != null)
            {
                v2rayn_fast_free(outPtr, outLen);
            }
        }
    }

    internal static bool TryPatchClashYaml(
        string rawYaml,
        ushort mixedPort,
        string logLevel,
        string externalController,
        string defaultSecret,
        bool allowLan,
        bool enableIpv6,
        string defaultMode,
        string? tunBlockYaml,
        out string effectiveSecret,
        out string patchedYaml)
    {
        effectiveSecret = string.Empty;
        patchedYaml = string.Empty;
        if (!IsAvailable || string.IsNullOrEmpty(rawYaml))
        {
            return false;
        }

        var specBuffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(specBuffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("mixed_port", mixedPort);
            writer.WriteString("log_level", logLevel);
            writer.WriteString("external_controller", externalController);
            writer.WriteString("default_secret", defaultSecret);
            writer.WriteBoolean("allow_lan", allowLan);
            writer.WriteBoolean("enable_ipv6", enableIpv6);
            writer.WriteString("default_mode", defaultMode);
            if (tunBlockYaml is not null)
            {
                writer.WriteString("tun_block_yaml", tunBlockYaml);
            }
            else
            {
                writer.WriteNull("tun_block_yaml");
            }
            writer.WriteEndObject();
        }

        var yamlByteLen = Encoding.UTF8.GetByteCount(rawYaml);
        var rentedYaml = ArrayPool<byte>.Shared.Rent(yamlByteLen);
        byte* outPtr = null;
        nuint outLen = 0;

        try
        {
            var writtenYaml = Encoding.UTF8.GetBytes(rawYaml.AsSpan(), rentedYaml.AsSpan(0, yamlByteLen));
            var specSpan = specBuffer.WrittenSpan;
            int status;
            fixed (byte* pYaml = rentedYaml)
            fixed (byte* pSpec = specSpan)
            {
                status = v2rayn_fast_patch_clash_yaml(
                    pYaml,
                    (nuint)writtenYaml,
                    pSpec,
                    (nuint)specSpan.Length,
                    &outPtr,
                    &outLen);
            }

            if (status != StatusOk || outPtr == null || outLen < 4 || outLen > (nuint)int.MaxValue)
            {
                return false;
            }

            var outSpan = new ReadOnlySpan<byte>(outPtr, (int)outLen);
            var secLen = BinaryPrimitives.ReadUInt32LittleEndian(outSpan[..4]);
            if (secLen > (uint)(outSpan.Length - 4))
            {
                return false;
            }

            effectiveSecret = secLen == 0
                ? string.Empty
                : Encoding.UTF8.GetString(outSpan.Slice(4, (int)secLen));
            var yamlOffset = 4 + (int)secLen;
            var yamlRem = outSpan.Length - yamlOffset;
            patchedYaml = yamlRem == 0
                ? string.Empty
                : Encoding.UTF8.GetString(outSpan.Slice(yamlOffset, yamlRem));
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rentedYaml);
            if (outPtr != null)
            {
                v2rayn_fast_free(outPtr, outLen);
            }
        }
    }

    internal static bool TryClassifyPatternsBatch(
        string excludePattern,
        IReadOnlyList<string> regionPatterns,
        IReadOnlyList<string> remarks,
        out uint[] masks)
    {
        masks = [];
        if (!IsAvailable || regionPatterns.Count == 0 || regionPatterns.Count > 32)
        {
            return false;
        }
        if (remarks.Count == 0)
        {
            return true;
        }

        if (!TryFrameStringsWithPrefix(excludePattern, regionPatterns, out var patBuf, out var patLen))
        {
            return false;
        }
        if (!TryFrameStrings(remarks, out var remBuf, out var remLen))
        {
            ArrayPool<byte>.Shared.Return(patBuf);
            return false;
        }

        byte* outPtr = null;
        nuint outLen = 0;

        try
        {
            int status;
            fixed (byte* pPat = patBuf)
            fixed (byte* pRem = remBuf)
            {
                status = v2rayn_fast_classify_patterns_batch(
                    pPat,
                    (nuint)patLen,
                    pRem,
                    (nuint)remLen,
                    &outPtr,
                    &outLen);
            }

            var expectedBytes = (long)remarks.Count * 4L;
            if (status != StatusOk
                || outPtr == null
                || outLen > (nuint)int.MaxValue
                || (long)outLen != expectedBytes)
            {
                return false;
            }

            var outSpan = new ReadOnlySpan<byte>(outPtr, (int)outLen);
            var res = new uint[remarks.Count];
            for (var i = 0; i < res.Length; i++)
            {
                res[i] = BinaryPrimitives.ReadUInt32LittleEndian(outSpan.Slice(i * 4, 4));
            }
            masks = res;
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(patBuf);
            ArrayPool<byte>.Shared.Return(remBuf);
            if (outPtr != null)
            {
                v2rayn_fast_free(outPtr, outLen);
            }
        }
    }

    internal static bool TryFilterLinesBatch(
        string pattern,
        IReadOnlyList<string> lines,
        out bool[] matches)
    {
        matches = [];
        if (!IsAvailable)
        {
            return false;
        }
        if (lines.Count == 0)
        {
            return true;
        }

        var safePat = pattern ?? string.Empty;
        var patByteLen = Encoding.UTF8.GetByteCount(safePat);
        var patBuf = ArrayPool<byte>.Shared.Rent(Math.Max(1, patByteLen));
        if (!TryFrameStrings(lines, out var linesBuf, out var linesLen))
        {
            ArrayPool<byte>.Shared.Return(patBuf);
            return false;
        }

        byte* outPtr = null;
        nuint outLen = 0;

        try
        {
            var writtenPat = patByteLen == 0
                ? 0
                : Encoding.UTF8.GetBytes(safePat.AsSpan(), patBuf.AsSpan(0, patByteLen));

            int status;
            fixed (byte* pPat = patBuf)
            fixed (byte* pLines = linesBuf)
            {
                status = v2rayn_fast_filter_lines_batch(
                    writtenPat == 0 ? null : pPat,
                    (nuint)writtenPat,
                    pLines,
                    (nuint)linesLen,
                    &outPtr,
                    &outLen);
            }

            if (status != StatusOk
                || outPtr == null
                || outLen > (nuint)int.MaxValue
                || (int)outLen != lines.Count)
            {
                return false;
            }

            var outSpan = new ReadOnlySpan<byte>(outPtr, (int)outLen);
            var res = new bool[lines.Count];
            for (var i = 0; i < res.Length; i++)
            {
                res[i] = outSpan[i] != 0;
            }
            matches = res;
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(patBuf);
            ArrayPool<byte>.Shared.Return(linesBuf);
            if (outPtr != null)
            {
                v2rayn_fast_free(outPtr, outLen);
            }
        }
    }

    private static bool TryFrameStrings(
        IReadOnlyList<string> items,
        out byte[] rentedBuffer,
        out int totalLength)
    {
        rentedBuffer = [];
        totalLength = 0;

        var total = 4L;
        for (var i = 0; i < items.Count; i++)
        {
            var s = items[i] ?? string.Empty;
            total += 4L + Encoding.UTF8.GetByteCount(s);
            if (total > int.MaxValue)
            {
                return false;
            }
        }

        var len = (int)total;
        var buf = ArrayPool<byte>.Shared.Rent(len);
        var span = buf.AsSpan(0, len);
        BinaryPrimitives.WriteUInt32LittleEndian(span[..4], (uint)items.Count);
        var cursor = 4;
        for (var i = 0; i < items.Count; i++)
        {
            var s = items[i] ?? string.Empty;
            var byteCount = s.Length == 0
                ? 0
                : Encoding.UTF8.GetBytes(s.AsSpan(), span[(cursor + 4)..]);
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(cursor, 4), (uint)byteCount);
            cursor += 4 + byteCount;
        }

        rentedBuffer = buf;
        totalLength = cursor;
        return true;
    }

    private static bool TryFrameStringsWithPrefix(
        string first,
        IReadOnlyList<string> rest,
        out byte[] rentedBuffer,
        out int totalLength)
    {
        rentedBuffer = [];
        totalLength = 0;

        var safeFirst = first ?? string.Empty;
        var totalCount = 1L + rest.Count;
        if (totalCount > uint.MaxValue)
        {
            return false;
        }

        var total = 4L + 4L + Encoding.UTF8.GetByteCount(safeFirst);
        for (var i = 0; i < rest.Count; i++)
        {
            var s = rest[i] ?? string.Empty;
            total += 4L + Encoding.UTF8.GetByteCount(s);
            if (total > int.MaxValue)
            {
                return false;
            }
        }

        var len = (int)total;
        var buf = ArrayPool<byte>.Shared.Rent(len);
        var span = buf.AsSpan(0, len);
        BinaryPrimitives.WriteUInt32LittleEndian(span[..4], (uint)totalCount);

        var cursor = 4;
        var firstBytes = safeFirst.Length == 0
            ? 0
            : Encoding.UTF8.GetBytes(safeFirst.AsSpan(), span[(cursor + 4)..]);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(cursor, 4), (uint)firstBytes);
        cursor += 4 + firstBytes;

        for (var i = 0; i < rest.Count; i++)
        {
            var s = rest[i] ?? string.Empty;
            var byteCount = s.Length == 0
                ? 0
                : Encoding.UTF8.GetBytes(s.AsSpan(), span[(cursor + 4)..]);
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(cursor, 4), (uint)byteCount);
            cursor += 4 + byteCount;
        }

        rentedBuffer = buf;
        totalLength = cursor;
        return true;
    }
}
