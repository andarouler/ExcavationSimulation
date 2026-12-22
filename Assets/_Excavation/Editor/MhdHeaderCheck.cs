using System;
using System.IO;
using MingRay;
using UnityEditor;
using UnityEngine;

// Self-check of the MHD parser with small temporary files
public static class MhdHeaderCheck
{
    const string Valid = "ObjectType = Image\nNDims = 3\nBinaryData = True\nBinaryDataByteOrderMSB = False\n" +
                         "DimSize = 2 3 4\nElementSpacing = 0.5 1 2.5\nElementType = MET_USHORT\nElementDataFile = check.raw\n";

    [MenuItem("Tools/Excavation/Check MHD Parser")]
    public static void Run()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mhd_check_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "check.mhd");
            var bytes = new byte[2 * 3 * 4 * 2];
            bytes[0] = 1;
            bytes[1] = 2;
            File.WriteAllBytes(Path.Combine(dir, "check.raw"), bytes);

            MhdHeader Read(string text)
            {
                File.WriteAllText(path, text);
                return MhdHeader.Read(path);
            }
            void Rejects(string from, string to, string reason)
            {
                try { Read(Valid.Replace(from, to)); }
                catch (InvalidDataException e) when (e.Message.Contains(reason)) { return; }
                throw new Exception($"'{to}' was not rejected because of '{reason}'");
            }

            var header = Read(Valid);
            Expect(header.Dimensions == new Vector3Int(2, 3, 4), "dimensions");
            Expect(header.SpacingMm == new Vector3(0.5f, 1f, 2.5f), "spacing per axis");
            Expect(header.SizeMetres == new Vector3(0.001f, 0.003f, 0.01f), "size in metres");
            Expect(header.Format == DataContentFormat.Uint16, "format");
            var dataset = header.LoadDataset();
            Expect(dataset.scale == header.SizeMetres && dataset.data[0] == 0x0201, "dataset");
            UnityEngine.Object.DestroyImmediate(dataset);
            Expect(Read(Valid.Replace("MSB = False", "MSB = True")).LoadDataset().data[0] == 0x0102, "big endian");
            Expect(Read("HeaderSize = -1\n" + Valid.Replace("MET_USHORT", "MET_UCHAR")).SkipBytes == 24, "HeaderSize = -1");

            Rejects("MET_USHORT", "MET_FLOAT", "MET_FLOAT");
            Rejects("NDims = 3", "NDims = 3\nCompressedData = True", "compressed");
            Rejects("NDims = 3", "NDims = 2", "3D");
            Rejects("ElementSpacing = 0.5 1 2.5\n", "", "ElementSpacing");
            Rejects("0.5 1 2.5", "0.5 0 2.5", "ElementSpacing");
            Rejects("0.5 1 2.5", "0.5 1", "ElementSpacing");
            Rejects("2 3 4", "2 3 5", "bytes");
            Rejects("check.raw", "LOCAL", "ElementDataFile");
            Rejects("check.raw", "missing.raw", "does not exist");
            Debug.Log("MHD parser check passed");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    static void Expect(bool ok, string what)
    {
        if (!ok)
            throw new Exception("MHD parser check failed: " + what);
    }
}
