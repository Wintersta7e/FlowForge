using System.Buffers.Binary;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace FlowForge.Core.Imaging;

/// <summary>
/// Takes the small previews out of the blocks some programs write beside a picture. After a change they would show
/// what is no longer there. A block that cannot be read is dropped, since nobody knows what it shows.
/// </summary>
internal static class EmbeddedPreviews
{
    private const string AdobeNamespace = "http://ns.adobe.com/xap/1.0/";
    private const int SignatureLength = 4;

    // Ids of the two preview kinds in a Photoshop block.
    private const int OldPreview = 1033;
    private const int Preview = 1036;

    /// <summary>The Photoshop block without its previews; null when it cannot be read.</summary>
    internal static byte[]? RemoveFromPhotoshop(byte[] block)
    {
        ReadOnlySpan<byte> name = "Photoshop 3.0\0"u8;
        int at = block.AsSpan().StartsWith(name) ? name.Length : 0;
        using var kept = new MemoryStream(block.Length);
        kept.Write(block, 0, at);
        while (at < block.Length)
        {
            if (ResourceLength(block.AsSpan(at)) is not { } length)
            {
                // Zeros may fill the block up; anything else is not understood.
                return block.AsSpan(at).IndexOfAnyExcept((byte)0) < 0 ? kept.ToArray() : null;
            }

            if (BinaryPrimitives.ReadUInt16BigEndian(block.AsSpan(at + SignatureLength)) is not (OldPreview or Preview))
            {
                kept.Write(block, at, length);
            }

            at += length;
        }

        return kept.ToArray();
    }

    /// <summary>The XMP text without its previews; null when it has some and cannot be read.</summary>
    internal static byte[]? RemoveFromXmp(byte[] block)
    {
        if (block.AsSpan().IndexOf("Thumbnails"u8) < 0)
        {
            return block;
        }

        try
        {
            var document = XDocument.Parse(Encoding.UTF8.GetString(block).Trim('\0', '\uFEFF', ' ', '\r', '\n'), LoadOptions.PreserveWhitespace);
            document.Descendants(XName.Get("Thumbnails", AdobeNamespace)).Remove();
            return Encoding.UTF8.GetBytes(document.ToString(SaveOptions.DisableFormatting));
        }
        catch (XmlException)
        {
            return null;
        }
    }

    // "8BIM", an id, a name with its length before it, the size of the data and the data; name and data end on even places.
    private static int? ResourceLength(ReadOnlySpan<byte> resource)
    {
        if (resource.Length < 12 || !resource.StartsWith("8BIM"u8))
        {
            return null;
        }

        int name = resource[6] + 1;
        int sizeAt = 6 + name + (name % 2);
        if (sizeAt + 4 > resource.Length)
        {
            return null;
        }

        uint size = BinaryPrimitives.ReadUInt32BigEndian(resource[sizeAt..]);
        int left = resource.Length - sizeAt - 4;
        return size > left ? null : sizeAt + 4 + (int)Math.Min(left, size + (size % 2));
    }
}
