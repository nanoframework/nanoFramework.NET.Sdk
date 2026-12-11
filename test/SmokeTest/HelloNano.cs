// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace SmokeTest
{
    public class HelloNano
    {
        public static int Add(int a, int b) => a + b;

        public static bool VerifyResources()
        {
            string text = RuntimeChecks.GetString(RuntimeChecks.StringResources.Greeting);
            byte[] data = RuntimeChecks.GetBytes(RuntimeChecks.BinaryResources.Bytes);

            if (text != "nanoFramework smoke test" || data == null || data.Length != 8)
            {
                return false;
            }

            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] != i + 1)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
