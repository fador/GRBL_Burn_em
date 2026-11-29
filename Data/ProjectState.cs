/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System.ComponentModel;
using System.Drawing;

namespace grbl_burn_em.Data;

public class ProjectState : INotifyPropertyChanged
{
    private static ProjectState? _instance;
    public static ProjectState Instance => _instance ??= new ProjectState();

    public BindingList<LaserObject> Objects { get; set; } = new();
    public BindingList<Layer> Layers { get; set; } = new();
    
    private Layer? _activeLayer;
    public Layer? ActiveLayer 
    { 
        get => _activeLayer; 
        set 
        { 
            _activeLayer = value; 
            OnPropertyChanged(nameof(ActiveLayer));
        } 
    }

    private List<LaserObject> _selectedObjects = new();
    public List<LaserObject> SelectedObjects
    {
        get => _selectedObjects;
        set
        {
            _selectedObjects = value;
            OnPropertyChanged(nameof(SelectedObjects));
            // Backward compatibility / Primary selection
             OnPropertyChanged(nameof(SelectedObject));
        }
    }

    public LaserObject? SelectedObject
    {
        get => _selectedObjects.FirstOrDefault();
        set
        {
            _selectedObjects.Clear();
            if(value != null) _selectedObjects.Add(value);
            OnPropertyChanged(nameof(SelectedObjects));
            OnPropertyChanged(nameof(SelectedObject));
        }
    }

    public ProjectState()
    {
        // Default Layer
        var defaultLayer = new Layer("Layer 0", Color.Black);
        Layers.Add(defaultLayer);
        ActiveLayer = defaultLayer;
    }

    public Guid AddObject(LaserObject obj)
    {
        if(ActiveLayer != null && obj.LayerId == Guid.Empty)
        {
            obj.LayerId = ActiveLayer.Id;
        }
        Objects.Add(obj);
        return obj.Id;
    }

    public void RemoveObject(LaserObject obj)
    {
        Objects.Remove(obj);
        if (_selectedObjects.Remove(obj))
        {
            OnPropertyChanged(nameof(SelectedObjects));
            OnPropertyChanged(nameof(SelectedObject));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
