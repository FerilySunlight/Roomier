namespace Roomier.Core;

/// <summary>What a file is, broadly. Colors the disk map. "Other" stays last.</summary>
public enum FileKind : byte { Video, Image, Audio, Archive, App, Document, Code, Data, Other }

public static class FileKinds
{
    public const int Count = (int)FileKind.Other + 1;

    static readonly Dictionary<string, FileKind> ByExtension = Build(
        (FileKind.Video, "mp4 mkv mov avi wmv webm m4v mpg mpeg flv m2ts mts vob 3gp ogv"),
        (FileKind.Image, "jpg jpeg png gif bmp webp heic heif avif tif tiff psd psb ai svg ico raw cr2 cr3 nef arw dng xcf kra exr hdr tga dds"),
        (FileKind.Audio, "mp3 flac wav m4a aac ogg opus wma aiff aif mid midi wem bnk"),
        (FileKind.Archive, "zip 7z rar gz tgz bz2 xz zst tar cab iso img wim esd nupkg whl jar apk crate"),
        (FileKind.App, "exe dll msi msix msixbundle appx appxbundle sys ocx drv mui msp msu com scr cpl pyd so node lib"),
        (FileKind.Document, "pdf doc docx xls xlsx ppt pptx odt ods odp rtf txt md epub mobi djvu one pst ost csv html htm chm"),
        (FileKind.Code, "cs c h cpp hpp cc js mjs ts tsx jsx py java kt go rs rb php swift lua sh ps1 bat cmd sql css scss json xml yml yaml toml xaml ipynb map pdb obj"),
        (FileKind.Data, "db sqlite sqlite3 mdf ldf edb dat bin pak pck vpk rpf ucas utoc uasset umap assets bundle resource bsa ba2 wad vhd vhdx vmdk vdi qcow2 gguf safetensors onnx pt pth ckpt parquet npy npz h5 dmp etl evtx log cache idx pack"));

    static readonly Dictionary<string, FileKind>.AlternateLookup<ReadOnlySpan<char>> Lookup =
        ByExtension.GetAlternateLookup<ReadOnlySpan<char>>();

    static Dictionary<string, FileKind> Build(params (FileKind Kind, string Extensions)[] groups)
    {
        var map = new Dictionary<string, FileKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var (kind, extensions) in groups)
            foreach (var e in extensions.Split(' ')) map.Add(e, kind);
        return map;
    }

    public static FileKind Of(ReadOnlySpan<char> fileName)
    {
        var dot = fileName.LastIndexOf('.');
        return dot >= 0 && Lookup.TryGetValue(fileName[(dot + 1)..], out var kind) ? kind : FileKind.Other;
    }
}
