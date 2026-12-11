// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using System.Threading;
using DeviceSmokeLibrary;

namespace DeviceSmokeApp
{
    public class Program
    {
        public static void Main()
        {
            int sum = SmokeChecks.Sum(new[] { 10, 20, 12 });
            if (sum != 42)
            {
                throw new Exception("Array and library check failed.");
            }

            Box<int> number = new Box<int>(sum);
            number.Value += 1;
            Box<string> text = new Box<string>("nanoFramework");
            if (number.Value != 43 || text.Value != "nanoFramework")
            {
                throw new Exception("Generic type check failed.");
            }

            if (!SmokeChecks.VerifyResources())
            {
                throw new Exception("String and binary resource check failed.");
            }

            Debug.WriteLine("DeviceSmokeApp: basic, generic and resource checks passed.");

            Thread.Sleep(Timeout.Infinite);
        }
    }
}
