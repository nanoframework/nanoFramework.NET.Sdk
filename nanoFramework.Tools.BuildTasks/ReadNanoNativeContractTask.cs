//
// Copyright (c) .NET Foundation and Contributors
// See LICENSE file in the project root for full license information.
//

using System;
using System.IO;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace nanoFramework.Tools
{
    public class ReadNanoNativeContractTask : Task
    {
        [Required]
        public string AssemblyPE { get; set; }

        public string PackageTags { get; set; }

        [Output]
        public string NativeContractHash { get; private set; }

        [Output]
        public bool HasNativeContractTag { get; private set; }

        public override bool Execute()
        {
            byte[] header;
            using (var stream = File.OpenRead(AssemblyPE))
            using (var reader = new BinaryReader(stream))
            {
                header = reader.ReadBytes(24);
            }

            if (!NanoNativeContractHeader.TryReadHash(header, out string hash))
            {
                Log.LogError("Invalid nanoFramework PE header in '{0}'.", AssemblyPE);
                return false;
            }

            NativeContractHash = hash;
            if (!NanoNativeContractHeader.TryValidatePackageTags(PackageTags, hash, out bool hasExpected))
            {
                Log.LogError("PackageTags contains a native contract tag inconsistent with the PE in '{0}'.", AssemblyPE);
                return false;
            }

            HasNativeContractTag = hasExpected;
            return true;
        }
    }

    internal static class NanoNativeContractHeader
    {
        internal static bool TryReadHash(byte[] header, out string hash)
        {
            hash = null;
            if (header.Length != 24 ||
                header[0] != 'N' || header[1] != 'F' || header[2] != 'M' ||
                header[3] != 'R' || header[4] != 'K' || header[5] != '2' ||
                header[6] != 0 || header[7] != 0)
            {
                return false;
            }

            uint value = (uint)(header[20] | header[21] << 8 | header[22] << 16 | header[23] << 24);
            hash = $"0x{value:X8}";
            return true;
        }

        internal static bool TryValidatePackageTags(string tags, string hash, out bool hasExpected)
        {
            string expected = $"nfnc-{hash}";
            hasExpected = false;
            foreach (string tag in (tags ?? "").Split(new[] { ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (tag.StartsWith("nfnc-", StringComparison.OrdinalIgnoreCase))
                {
                    if (hash == "0x00000000" || !tag.Equals(expected, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    hasExpected = true;
                }
            }

            return true;
        }
    }
}
