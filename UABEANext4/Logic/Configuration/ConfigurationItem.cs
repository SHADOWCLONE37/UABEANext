using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace UABEANext4.Logic.Configuration;

public abstract class ConfigurationItemBase : ObservableObject
{
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;

    protected static (string, string?) GetBaseAttrs(PropertyInfo property)
    {
        var titleAttr = property.GetCustomAttribute<ConfigTitle>();
        var descAttr = property.GetCustomAttribute<ConfigDesc>();
        if (titleAttr is null)
        {
            throw new Exception("Missing title for settings property");
        }

        return (
            titleAttr.Title,
            descAttr?.Description
        );
    }
}

public partial class ConfigurationIntegerItem : ConfigurationItemBase
{
    private readonly PropertyInfo _property;
    private readonly ConfigurationValues _configSettings;

    [ObservableProperty] private int? _rangeMin;
    [ObservableProperty] private int? _rangeMax;

    public ConfigurationIntegerItem(PropertyInfo property, ConfigurationValues configValues)
    {
        _property = property;
        _configSettings = configValues;

        var (title, desc) = GetBaseAttrs(property);
        Title = title;
        Description = desc ?? "暂无说明。";

        var range = property.GetCustomAttribute<ConfigRange>();
        RangeMin = range?.Minimum;
        RangeMax = range?.Maximum;

        _configSettings.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == _property.Name)
            {
                OnPropertyChanged(nameof(Value));
            }
        };
    }

    public int Value
    {
        get => (int)_property.GetValue(_configSettings)!;
        set => _property.SetValue(_configSettings, value);
    }
}

public class ConfigurationBooleanItem : ConfigurationItemBase
{
    private readonly PropertyInfo _property;
    private readonly ConfigurationValues _configSettings;

    public ConfigurationBooleanItem(PropertyInfo property, ConfigurationValues configValues)
    {
        _property = property;
        _configSettings = configValues;

        var (title, desc) = GetBaseAttrs(property);
        Title = title;
        Description = desc ?? "暂无说明。";

        _configSettings.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == _property.Name)
            {
                OnPropertyChanged(nameof(Value));
            }
        };
    }

    public bool Value
    {
        get => (bool)_property.GetValue(_configSettings)!;
        set => _property.SetValue(_configSettings, value);
    }
}

public partial class ConfigurationEnumItem : ConfigurationItemBase
{
    private readonly PropertyInfo _property;
    private readonly ConfigurationValues _configSettings;

    private readonly Type _enumType;

    [ObservableProperty] private IReadOnlyList<string> _enumValues;

    private static string Display(string name) => name switch
    {
        "Auto" => "跟随系统", "Dark" => "深色", "Light" => "浅色", _ => name
    };

    public ConfigurationEnumItem(PropertyInfo property, ConfigurationValues configSettings)
    {
        _property = property;
        _configSettings = configSettings;

        _enumType = property.PropertyType;
        _enumValues = Enum.GetNames(_enumType).Select(Display).ToList().AsReadOnly();

        var (title, desc) = GetBaseAttrs(property);
        Title = title;
        Description = desc ?? "暂无说明。";

        _configSettings.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == _property.Name)
            {
                OnPropertyChanged(nameof(Value));
            }
        };
    }

    public string Value
    {
        get => Display(Enum.GetName(_enumType, _property.GetValue(_configSettings)!) ?? "未知");
        set
        {
            if (Enum.TryParse(_enumType, Enum.GetNames(_enumType).FirstOrDefault(n => Display(n)==value), out var enumValue))
            {
                _property.SetValue(_configSettings, enumValue);
            }
            else
            {
                var zeroValue = Enum.GetValues(_enumType).GetValue(0);
                _property.SetValue(_configSettings, zeroValue);
            }
        }
    }
}