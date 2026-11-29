/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Collections.Generic;
using System.Linq;

namespace grbl_burn_em.Data.Commands;

public class UngroupCommand : ICommand
{
    private readonly List<LaserGroup> _groupsToUngroup;
    private readonly Dictionary<LaserGroup, List<LaserObject>> _groupChildren = new();
    private readonly Dictionary<LaserGroup, List<LaserObject>> _unpackedChildren = new();
    
    public string Description => "Ungroup objects";

    public UngroupCommand(IEnumerable<LaserObject> objects)
    {
        _groupsToUngroup = objects.OfType<LaserGroup>().ToList();
        foreach(var grp in _groupsToUngroup)
        {
            _groupChildren[grp] = new List<LaserObject>(grp.Children);
        }
    }

    public void Execute()
    {
        var newSelection = new List<LaserObject>();
        
        foreach(var grp in _groupsToUngroup)
        {
            ProjectState.Instance.RemoveObject(grp);

            if (!_unpackedChildren.TryGetValue(grp, out var unpacked))
            {
                unpacked = Math.Abs(grp.Rotation) > 0.001f
                    ? LaserGroup.CreateRotatedChildren(grp)
                    : new List<LaserObject>(_groupChildren[grp]);
                _unpackedChildren[grp] = unpacked;
            }
            
            foreach(var child in unpacked)
            {
                child.Parent = null;
                ProjectState.Instance.AddObject(child);
                newSelection.Add(child);
            }
        }
        
        ProjectState.Instance.SelectedObjects = newSelection;
    }

    public void Undo()
    {
        // Re-create groups
        foreach(var grp in _groupsToUngroup)
        {
            if (_unpackedChildren.TryGetValue(grp, out var unpacked))
            {
                foreach(var child in unpacked)
                {
                    ProjectState.Instance.RemoveObject(child);
                }
            }
            foreach(var child in _groupChildren[grp])
            {
                child.Parent = grp;
            }
            ProjectState.Instance.AddObject(grp);
        }
        
        ProjectState.Instance.SelectedObjects = new List<LaserObject>(_groupsToUngroup);
    }
}
