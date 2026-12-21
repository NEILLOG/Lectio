using System.Security.Cryptography;
using System.Text;
using NPOI.POIFS.Crypt;
using NPOI.POIFS.FileSystem;

namespace Lectio.Parsers.OpenSource.Tests;

/// <summary>
/// Generates encrypted and damaged samples at test time so no binary fixtures are committed.
/// </summary>
internal static class ErrorSamples
{
    private static readonly byte[] PdfPadding =
    [
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A,
    ];

    /// <summary>
    /// Wraps an OOXML package into an agile-encrypted OLE compound file, exactly as Office does for password-protected files.
    /// </summary>
    public static byte[] EncryptOoxml(byte[] plainPackage, string password)
    {
        // The agile builder lives in NPOI.OOXML and is resolved by name, so the assembly must already be loaded.
        _ = typeof(NPOI.XSSF.UserModel.XSSFWorkbook).Assembly;
        var fs = new POIFSFileSystem();
        var info = new EncryptionInfo(EncryptionMode.Agile);
        Encryptor encryptor = info.Encryptor;
        encryptor.ConfirmPassword(password);

        using (Stream dataStream = encryptor.GetDataStream(fs))
        {
            dataStream.Write(plainPackage, 0, plainPackage.Length);
        }

        using var output = new MemoryStream();
        fs.WriteFileSystem(output);
        return output.ToArray();
    }

    /// <summary>
    /// Builds a one-page PDF protected with the standard security handler (RC4, 128-bit, revision 3).
    /// </summary>
    public static byte[] CreateEncryptedPdf(string userPassword, string pageText)
    {
        byte[] fileId = MD5.HashData(Encoding.ASCII.GetBytes("lectio-test-id"));
        byte[] ownerEntry = MD5.HashData(Encoding.ASCII.GetBytes("lectio-owner")).Concat(MD5.HashData(Encoding.ASCII.GetBytes("lectio-owner2"))).ToArray();
        const int permissions = -4;

        byte[] key = ComputeEncryptionKey(userPassword, ownerEntry, permissions, fileId);
        byte[] userEntry = ComputeUserEntry(key, fileId);

        string content = $"BT /F1 12 Tf 40 700 Td ({pageText}) Tj ET";
        byte[] encryptedContent = Rc4(ObjectKey(key, 4), Encoding.ASCII.GetBytes(content));

        using var ms = new MemoryStream();
        var offsets = new Dictionary<int, long>();

        void Write(string text) => ms.Write(Encoding.ASCII.GetBytes(text));
        void BeginObject(int number)
        {
            offsets[number] = ms.Position;
            Write($"{number} 0 obj\n");
        }

        Write("%PDF-1.4\n");
        BeginObject(1);
        Write("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        BeginObject(2);
        Write("<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        BeginObject(3);
        Write("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>\nendobj\n");
        BeginObject(4);
        Write($"<< /Length {encryptedContent.Length} >>\nstream\n");
        ms.Write(encryptedContent);
        Write("\nendstream\nendobj\n");
        BeginObject(5);
        Write("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        BeginObject(6);
        Write($"<< /Filter /Standard /V 2 /R 3 /Length 128 /P {permissions} /O <{Convert.ToHexString(ownerEntry)}> /U <{Convert.ToHexString(userEntry)}> >>\nendobj\n");

        long xrefOffset = ms.Position;
        Write("xref\n0 7\n0000000000 65535 f \n");
        for (int i = 1; i <= 6; i++)
        {
            Write($"{offsets[i]:D10} 00000 n \n");
        }

        string hexId = Convert.ToHexString(fileId);
        Write($"trailer\n<< /Size 7 /Root 1 0 R /Encrypt 6 0 R /ID [<{hexId}> <{hexId}>] >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return ms.ToArray();
    }

    private static byte[] ComputeEncryptionKey(string password, byte[] ownerEntry, int permissions, byte[] fileId)
    {
        byte[] padded = PadPassword(password);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        hash.AppendData(padded);
        hash.AppendData(ownerEntry);
        hash.AppendData(BitConverter.GetBytes(permissions));
        hash.AppendData(fileId);
        byte[] digest = hash.GetHashAndReset();

        for (int i = 0; i < 50; i++)
        {
            digest = MD5.HashData(digest.AsSpan(0, 16));
        }

        return digest.AsSpan(0, 16).ToArray();
    }

    private static byte[] ComputeUserEntry(byte[] key, byte[] fileId)
    {
        byte[] digest = MD5.HashData([.. PdfPadding, .. fileId]);
        byte[] encrypted = Rc4(key, digest);
        for (int i = 1; i <= 19; i++)
        {
            byte[] iterationKey = key.Select(b => (byte)(b ^ i)).ToArray();
            encrypted = Rc4(iterationKey, encrypted);
        }

        return [.. encrypted, .. new byte[16]];
    }

    private static byte[] ObjectKey(byte[] key, int objectNumber)
    {
        byte[] input = [.. key, (byte)objectNumber, 0, 0, 0, 0];
        return MD5.HashData(input).AsSpan(0, Math.Min(key.Length + 5, 16)).ToArray();
    }

    private static byte[] PadPassword(string password)
    {
        byte[] bytes = Encoding.Latin1.GetBytes(password);
        return [.. bytes.Take(32), .. PdfPadding.Take(32 - Math.Min(32, bytes.Length))];
    }

    private static byte[] Rc4(byte[] key, byte[] data)
    {
        int[] s = Enumerable.Range(0, 256).ToArray();
        int j = 0;
        for (int i = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
        }

        byte[] output = new byte[data.Length];
        int a = 0;
        int b = 0;
        for (int n = 0; n < data.Length; n++)
        {
            a = (a + 1) & 0xFF;
            b = (b + s[a]) & 0xFF;
            (s[a], s[b]) = (s[b], s[a]);
            output[n] = (byte)(data[n] ^ s[(s[a] + s[b]) & 0xFF]);
        }

        return output;
    }
}
