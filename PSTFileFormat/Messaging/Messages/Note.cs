/* Copyright (C) 2017 ROM Knowledgeware. All rights reserved.
 * 
 * You can redistribute this program and/or modify it under the terms of
 * the GNU Lesser Public License as published by the Free Software Foundation,
 * either version 3 of the License, or (at your option) any later version.
 * 
 * Modified 2026-12-22 in ptsystems/pstfileformat-ng: fork: default code page is UTF-8 instead of Hebrew.
 * Maintainer: Tal Aloni <tal@kmrom.com>
 */
using System;
using System.Collections.Generic;
using System.Text;
using Utilities;

namespace PSTFileFormat
{
    /// <summary>
    /// Mail Message
    /// </summary>
    public class Note : MessageObject
    {
        protected Note(PSTNode node) : base(node)
        {
        }

        public override void SaveChanges()
        {
            base.SaveChanges();
        }

        public static Note GetNote(PSTFile file, NodeID nodeID)
        {
            PSTNode node = file.GetNode(nodeID);
            NamedPropertyContext pc = node.PC;
            if (pc != null)
            {
                return new Note(node);
            }
            else
            {
                return null;
            }
        }

        public static Note CreateNewNote(PSTFile file, NodeID parentNodeID)
        {
            return CreateNewNote(file, parentNodeID, Guid.NewGuid());
        }

        public static Note CreateNewNote(PSTFile file, NodeID parentNodeID, Guid searchKey)
        {
            MessageObject message = CreateNewMessage(file, FolderItemTypeName.Note, parentNodeID, searchKey);
            Note note = new Note(message);
            note.MessageFlags = MessageFlags.MSGFLAG_READ;
            note.InternetCodepage = 65001; // fork: UTF-8, was 1255 (Hebrew)
            note.MessageDeliveryTime = DateTime.UtcNow;
            note.ClientSubmitTime = DateTime.UtcNow;
            note.SideEffects = SideEffectsFlags.seOpenForCtxMenu | SideEffectsFlags.seOpenToMove | SideEffectsFlags.seOpenToCopy | SideEffectsFlags.seCoerceToInbox | SideEffectsFlags.seOpenToDelete;
            note.Importance = MessageImportance.Normal;
            note.Priority = MessagePriority.Normal;

            note.IconIndex = IconIndex.NewMail;
            return note;
        }
    }
}
