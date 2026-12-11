// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace DeviceSmokeLibrary
{
    public static class SmokeChecks
    {
        public static int Sum(int[] values)
        {
            int total = 0;
            for (int i = 0; i < values.Length; i++)
            {
                total += values[i];
            }

            return total;
        }

        public static bool VerifyResources()
        {
            string greeting = DeviceResources.GetString(DeviceResources.StringResources.Greeting);
            byte[] data = DeviceResources.GetBytes(DeviceResources.BinaryResources.Bytes);

            if (greeting != "nanoFramework device resources" || data == null || data.Length != 8)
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

    public class Box<T>
    {
        public Box(T value)
        {
            Value = value;
        }

        public T Value { get; set; }
    }
}
