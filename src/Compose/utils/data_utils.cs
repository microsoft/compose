////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////
//
//  Copyright (C) Microsoft. All rights reserved.
//
//  Module Name:
//      data_utils.cs
//
//  Abstract:
//      Generic byte and data inspection helpers.
//

using System;

namespace Compose.Utils
{
    /// <summary>
    /// Generic byte and data inspection helpers.
    /// </summary>
    internal static class DataUtils
    {
        /// <summary>
        /// Returns whether byte content contains a null byte and should be treated as binary text input.
        /// </summary>
        internal static bool IsBinary(byte[] bytes) =>
            bytes is not null && Array.IndexOf(bytes, (byte)0) >= 0;
    }
}
