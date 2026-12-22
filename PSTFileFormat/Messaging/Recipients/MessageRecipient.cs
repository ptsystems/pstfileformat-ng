/* Copyright (C) 2012-2016 ROM Knowledgeware. All rights reserved.
 * 
 * You can redistribute this program and/or modify it under the terms of
 * the GNU Lesser Public License as published by the Free Software Foundation,
 * either version 3 of the License, or (at your option) any later version.
 * 
 * Modified 2026-12-22 in ptsystems/pstfileformat-ng: fork: recipient type (To, Cc, Bcc).
 * Maintainer: Tal Aloni <tal@kmrom.com>
 */
using System;
using System.Collections.Generic;
using System.Text;

namespace PSTFileFormat
{
    public class MessageRecipient
    {
        public string DisplayName;
        public string EmailAddress;
        public bool IsOrganizer;
        public RecipientType RecipientType = RecipientType.To; // fork

        public MessageRecipient()
        { 
        }

        public MessageRecipient(string displayName, string emailAddress, bool isOrganizer)
        {
            DisplayName = displayName;
            EmailAddress = emailAddress;
            IsOrganizer = isOrganizer;
        }

        // fork
        public MessageRecipient(string displayName, string emailAddress, RecipientType recipientType)
            : this(displayName, emailAddress, false)
        {
            RecipientType = recipientType;
        }
    }
}
