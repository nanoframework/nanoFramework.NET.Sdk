//
// Copyright (c) .NET Foundation and Contributors
// See LICENSE file in the project root for full license information.
//

using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace nanoFramework.Tools.BuildTasks.Tests
{
    [TestClass]
    public class ReadNanoNativeContractTaskTests
    {
        [TestMethod]
        public void TryReadHash_ReadsLittleEndianNativeHash()
        {
            byte[] header = new byte[24];
            Array.Copy(new byte[] { 78, 70, 77, 82, 75, 50 }, header, 6);
            header[20] = 0x78;
            header[21] = 0x56;
            header[22] = 0x34;
            header[23] = 0xF2;
            Assert.IsTrue(NanoNativeContractHeader.TryReadHash(header, out string hash));
            Assert.AreEqual("0xF2345678", hash);
        }

        [TestMethod]
        public void TryReadHash_RejectsShortOrInvalidHeader()
        {
            foreach (byte[] bytes in new[] { new byte[23], new byte[24] })
            {
                Assert.IsFalse(NanoNativeContractHeader.TryReadHash(bytes, out _));
            }
        }

        [TestMethod]
        public void TryValidatePackageTags_DetectsMatchingTags()
        {
            Assert.IsTrue(NanoNativeContractHeader.TryValidatePackageTags("author;other", "0x12345678", out bool hasTag));
            Assert.IsFalse(hasTag);
            Assert.IsTrue(NanoNativeContractHeader.TryValidatePackageTags("author nfnc-0x12345678", "0x12345678", out hasTag));
            Assert.IsTrue(hasTag);
            Assert.IsTrue(NanoNativeContractHeader.TryValidatePackageTags("author", "0x00000000", out hasTag));
            Assert.IsFalse(hasTag);
        }

        [TestMethod]
        public void TryValidatePackageTags_RejectsConflictingOrStaleTags()
        {
            Assert.IsFalse(NanoNativeContractHeader.TryValidatePackageTags("author;NFNC-0xDEADBEEF", "0x12345678", out _));
            Assert.IsFalse(NanoNativeContractHeader.TryValidatePackageTags("nfnc-0x12345678", "0x00000000", out _));
        }
    }
}
