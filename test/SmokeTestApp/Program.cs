// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using SmokeTest;

namespace SmokeTestApp
{
    public class Program
    {
        public static void Main()
        {
            if (HelloNano.Add(19, 23) != 42)
            {
                throw new Exception("Smoke test library returned an unexpected result.");
            }

            if (!HelloNano.VerifyResources())
            {
                throw new Exception("Smoke test resources returned unexpected values.");
            }

            Debug.WriteLine("SmokeTestApp: library and resource checks passed.");
        }
    }
}
