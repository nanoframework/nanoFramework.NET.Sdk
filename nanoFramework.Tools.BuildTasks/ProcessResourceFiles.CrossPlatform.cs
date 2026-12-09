//
// Copyright (c) .NET Foundation and Contributors
// See LICENSE file in the project root for full license information.
//
// Cross-platform (net8.0+) companion for ProcessResourceFiles.
//
// On .NET Framework the resource pipeline relies on System.Windows.Forms
// (ResXResourceReader) and System.Drawing (GDI+) which are Windows-only and
// unavailable under `dotnet build`. This file provides the cross-platform
// equivalents used when the build task runs on modern .NET:
//
//   * NanoResxResourceReader - a focused .resx reader covering the cases the
//     nanoFramework pipeline uses (inline strings, ResXFileRef linked files read
//     as string or raw bytes whatever type they declare, and base64 byte-array blobs).
// Bitmap decoding for both task frameworks lives in CrossPlatformBitmap.cs.
//

#if !NETFRAMEWORK

using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Text;
using System.Xml;

namespace nanoFramework.Tools
{
    /// <summary>
    /// Minimal cross-platform .resx reader.
    /// Implements just enough of the .resx schema for the nanoFramework resource
    /// pipeline: inline string values, <see cref="System.Resources.ResXFileRef"/>
    /// style file references (resolved to <c>string</c> for text, otherwise to <c>byte[]</c>), and
    /// inline base64 byte arrays. Anything requiring runtime type activation
    /// (BinaryFormatter-serialized objects) is reported as unsupported.
    /// </summary>
    internal sealed class NanoResxResourceReader : IResourceReader
    {
        private const string ResXFileRefTypeMarker = "ResXFileRef";
        private const string ByteArrayMimeType = "application/x-microsoft.net.object.bytearray.base64";

        private readonly Hashtable _resources = new Hashtable();

        internal NanoResxResourceReader(TextReader reader, string basePath)
        {
            Parse(reader, basePath);
        }

        private void Parse(TextReader reader, string basePath)
        {
            XmlDocument doc = new XmlDocument();
            doc.Load(reader);

            XmlNodeList dataNodes = doc.SelectNodes("/root/data");
            if (dataNodes == null)
            {
                return;
            }

            foreach (XmlNode dataNode in dataNodes)
            {
                string name = dataNode.Attributes?["name"]?.Value;
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                string type = dataNode.Attributes?["type"]?.Value;
                string mimetype = dataNode.Attributes?["mimetype"]?.Value;
                XmlNode valueNode = dataNode.SelectSingleNode("value");
                string rawValue = valueNode != null ? valueNode.InnerText : string.Empty;

                object value = ResolveValue(type, mimetype, rawValue, basePath);
                if (value != null)
                {
                    _resources[name] = value;
                }
            }
        }

        private object ResolveValue(string type, string mimetype, string rawValue, string basePath)
        {
            // Inline base64 byte array (e.g. small binary blobs embedded in the .resx).
            if (!string.IsNullOrEmpty(mimetype))
            {
                if (string.Equals(mimetype, ByteArrayMimeType, StringComparison.OrdinalIgnoreCase))
                {
                    return Convert.FromBase64String(rawValue.Trim());
                }

                throw new NotSupportedException(
                    $"Resource mimetype '{mimetype}' is not supported when building with 'dotnet build'. " +
                    "Use full .NET Framework MSBuild / Visual Studio for this resource.");
            }

            // File reference (ResXFileRef): "<path>;<type>[;<encoding>]".
            if (!string.IsNullOrEmpty(type) && type.Contains(ResXFileRefTypeMarker))
            {
                return ResolveFileRef(rawValue, basePath);
            }

            // Anything else with an explicit non-primitive type is not supported here.
            if (!string.IsNullOrEmpty(type) && !IsStringType(type))
            {
                throw new NotSupportedException(
                    $"Resource type '{type}' is not supported when building with 'dotnet build'. " +
                    "Use full .NET Framework MSBuild / Visual Studio for this resource.");
            }

            // Plain inline string.
            return rawValue;
        }

        private object ResolveFileRef(string fileRef, string basePath)
        {
            // Format: filePath;typeName[;encoding]
            string[] parts = SplitFileRef(fileRef);
            string path = parts[0].Trim();
            string typeName = parts.Length > 1 ? parts[1].Trim() : "System.Byte[]";

            string resolvedPath = Path.IsPathRooted(path)
                ? path
                : Path.GetFullPath(Path.Combine(basePath ?? Directory.GetCurrentDirectory(), path));

            if (IsStringType(typeName))
            {
                Encoding encoding = Encoding.UTF8;
                if (parts.Length > 2 && !string.IsNullOrWhiteSpace(parts[2]))
                {
                    try
                    {
                        encoding = Encoding.GetEncoding(parts[2].Trim());
                    }
                    catch (ArgumentException)
                    {
                        // fall back to UTF-8
                    }
                }

                return File.ReadAllText(resolvedPath, encoding);
            }

            // Anything that isn't text is read as raw bytes, ignoring the type declared in the resx.
            // Depending on the VS version, the resource editor declares images as System.Drawing.Bitmap
            // or as System.Byte[], and other files as System.IO.MemoryStream. Mirrors the .NET Framework
            // path (ProcessResourceFiles.GetDataNodeValue).
            return File.ReadAllBytes(resolvedPath);
        }

        /// <summary>
        /// Splits a ResXFileRef value into [path, type, encoding]. The path may itself
        /// contain ';' so we only split on the separators that precede the type/encoding.
        /// </summary>
        private static string[] SplitFileRef(string fileRef)
        {
            // ResXFileRef.Parse splits on ';' into at most 3 segments, but a quoted path
            // ("path";type;encoding) protects a path containing ';'. Handle the quoted form.
            fileRef = fileRef.Trim();
            if (fileRef.StartsWith("\""))
            {
                int closingQuote = fileRef.IndexOf('"', 1);
                if (closingQuote > 0)
                {
                    string path = fileRef.Substring(1, closingQuote - 1);
                    string remainder = fileRef.Substring(closingQuote + 1).TrimStart(';');
                    string[] rest = remainder.Split(';');
                    string[] result = new string[1 + rest.Length];
                    result[0] = path;
                    Array.Copy(rest, 0, result, 1, rest.Length);
                    return result;
                }
            }

            return fileRef.Split(';');
        }

        private static bool IsStringType(string typeName)
        {
            return typeName != null && typeName.StartsWith("System.String", StringComparison.Ordinal);
        }

        #region IResourceReader / IEnumerable / IDisposable

        public IDictionaryEnumerator GetEnumerator()
        {
            return _resources.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return _resources.GetEnumerator();
        }

        public void Close()
        {
            _resources.Clear();
        }

        public void Dispose()
        {
            Close();
        }

        #endregion
    }

}

#endif
