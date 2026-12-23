using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MingRay;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

// MetaImage (.mhd) text header with its separate raw data file. Works at runtime and in the editor.
// Throws InvalidDataException for anything it cannot load correctly.
// Limitation: Offset and TransformMatrix are ignored; read them once volumes have to be registered to each other
public class MhdHeader
{
    // MingRay reads integers only and casts to int, so MET_UINT and MET_FLOAT would lose data
    static readonly Dictionary<string, (DataContentFormat format, int bytes)> ElementTypes = new()
    {
        { "MET_CHAR", (DataContentFormat.Int8, 1) },
        { "MET_UCHAR", (DataContentFormat.Uint8, 1) },
        { "MET_SHORT", (DataContentFormat.Int16, 2) },
        { "MET_USHORT", (DataContentFormat.Uint16, 2) },
        { "MET_INT", (DataContentFormat.Int32, 4) },
    };

    public Vector3Int Dimensions { get; private set; }
    public Vector3 SpacingMm { get; private set; } // per axis, voxels need not be cubes
    public DataContentFormat Format { get; private set; }
    public Endianness Endianness { get; private set; }
    public string DataPath { get; private set; }
    public int SkipBytes { get; private set; }

    public Vector3 SizeMetres => Vector3.Scale(SpacingMm, Dimensions) * 0.001f;

    public static MhdHeader Read(string path)
    {
        var fields = new Dictionary<string, string>();
        foreach (string line in File.ReadLines(path))
        {
            int separator = line.IndexOf('=');
            if (separator < 0)
                continue;
            string key = line.Substring(0, separator).Trim();
            fields[key] = line.Substring(separator + 1).Trim();
            if (key == "ElementDataFile")
                break; // last header field; binary data may follow
        }

        string Get(string key, string fallback = null) =>
            fields.TryGetValue(key, out string value) ? value
            : fallback ?? throw Error(path, $"{key} is missing");
        bool Flag(string key, bool fallback) =>
            bool.TryParse(Get(key, fallback.ToString()), out bool value) ? value
            : throw Error(path, $"{key} must be True or False");
        float[] Numbers(string key, int count)
        {
            var parts = Get(key).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var values = new float[parts.Length];
            for (int i = 0; i < parts.Length; i++)
                if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || !(values[i] > 0f) || float.IsInfinity(values[i]))
                    throw Error(path, $"{key} must contain positive numbers, found '{parts[i]}'");
            return values.Length == count ? values : throw Error(path, $"{key} needs {count} values, found {values.Length}");
        }

        if (Get("NDims") != "3")
            throw Error(path, "only 3D images are supported");
        if (Flag("CompressedData", false))
            throw Error(path, "compressed data is not supported, save the image uncompressed");
        if (!Flag("BinaryData", true))
            throw Error(path, "ASCII data is not supported");
        if (Get("ElementNumberOfChannels", "1") != "1")
            throw Error(path, "only single-channel images are supported");
        string elementType = Get("ElementType");
        if (!ElementTypes.TryGetValue(elementType, out var type))
            throw Error(path, $"ElementType {elementType} is not supported, use one of {string.Join(", ", ElementTypes.Keys)}");
        string dataFile = Get("ElementDataFile");
        if (dataFile == "LOCAL" || dataFile.StartsWith("LIST") || dataFile.Contains('%'))
            throw Error(path, $"ElementDataFile must name one separate raw file, found '{dataFile}'");

        float[] dims = Numbers("DimSize", 3);
        if (dims.Any(d => d != Mathf.Floor(d)) || (double)dims[0] * dims[1] * dims[2] > int.MaxValue)
            throw Error(path, "DimSize must be whole numbers with at most 2^31 - 1 voxels in total");
        float[] spacing = Numbers("ElementSpacing", 3);

        var header = new MhdHeader
        {
            Dimensions = new Vector3Int((int)dims[0], (int)dims[1], (int)dims[2]),
            SpacingMm = new Vector3(spacing[0], spacing[1], spacing[2]),
            Format = type.format,
            Endianness = Flag("BinaryDataByteOrderMSB", Flag("ElementByteOrderMSB", false)) ? Endianness.BigEndian : Endianness.LittleEndian,
            DataPath = Path.Combine(Path.GetDirectoryName(path), dataFile).Replace('\\', '/'),
        };

        if (!File.Exists(header.DataPath))
            throw Error(path, $"data file '{header.DataPath}' does not exist");
        long fileBytes = new FileInfo(header.DataPath).Length;
        long dataBytes = (long)header.Dimensions.x * header.Dimensions.y * header.Dimensions.z * type.bytes;
        if (!int.TryParse(Get("HeaderSize", "0"), out int skip) || skip < -1)
            throw Error(path, "HeaderSize must be -1, 0 or a positive number");
        long skipBytes = skip == -1 ? fileBytes - dataBytes : skip; // -1 = data sits at the end of the file
        if (skipBytes < 0 || skipBytes > int.MaxValue || skipBytes + dataBytes > fileBytes)
            throw Error(path, $"data file has {fileBytes} bytes, header needs {dataBytes}");
        header.SkipBytes = (int)skipBytes;
        return header;
    }

    // Dataset whose scale is the physical size in metres
    public VolumeDataset LoadDataset()
    {
        var dataset = new RawDatasetImporter(DataPath, Dimensions.x, Dimensions.y, Dimensions.z, Format, Endianness, SkipBytes).Import();
        if (dataset == null)
            throw new InvalidDataException($"Could not read '{DataPath}'");
        dataset.scale = SizeMetres;
        return dataset;
    }

    // Per-voxel bytes (labels, distances) as an R8 texture; a shader reads value / 255
    public Texture3D LoadTexture()
    {
        if (Format != DataContentFormat.Uint8)
            throw new InvalidDataException($"'{DataPath}' must be MET_UCHAR to be loaded as a texture");
        int limit = SystemInfo.maxTexture3DSize;
        if (Mathf.Max(Dimensions.x, Dimensions.y, Dimensions.z) > limit)
            throw new InvalidDataException($"'{DataPath}' exceeds the 3D texture limit of {limit} voxels per axis");

        byte[] bytes;
        using (var reader = new BinaryReader(File.OpenRead(DataPath)))
        {
            reader.BaseStream.Seek(SkipBytes, SeekOrigin.Begin);
            bytes = reader.ReadBytes(Dimensions.x * Dimensions.y * Dimensions.z);
        }
        var texture = new Texture3D(Dimensions.x, Dimensions.y, Dimensions.z, GraphicsFormat.R8_UNorm, TextureCreationFlags.None)
        {
            name = Path.GetFileNameWithoutExtension(DataPath),
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
        };
        texture.SetPixelData(bytes, 0);
        texture.Apply(false);
        return texture;
    }

    static InvalidDataException Error(string path, string message) => new($"{Path.GetFileName(path)}: {message}");
}
