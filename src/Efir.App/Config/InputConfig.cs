using System.Text.Json;
using System.Text.Json.Serialization;

namespace Efir.Config;

/// <summary>
/// Действия, которые можно назначить на кнопку мыши или клавиатуры.
/// </summary>
public enum ActionId
{
    None = 0,
    PlayPause,
    Fullscreen,
    ToggleFavorites,
    FavoriteAdd,
    VolumeUp,
    VolumeDown,
    Mute,
    SeekForward,
    SeekBackward,
    ChannelNext,
    ChannelPrev,
    ExitToChannels,
    PictureInPicture,
    OpenCinemaMenu,
    ResyncAudio
}

/// <summary>
/// Привязка одного «жеста» мыши к действию.
/// Нотация жеста: "Left", "Right", "Middle", "WheelUp", "WheelDown",
/// с модификаторами через плюс: "Ctrl+WheelUp", "Alt+WheelUp".
/// </summary>
public sealed class MouseBinding
{
    public string Gesture { get; set; } = "";
    public ActionId Action { get; set; }
}

/// <summary>
/// Конфиг управления мышью. Хранится в %AppData%\Efir\input.json.
/// </summary>
public sealed class InputConfig
{
    public List<MouseBinding> Bindings { get; set; } = new();

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Схема по умолчанию.</summary>
    public static InputConfig Default() => new()
    {
        Bindings = new List<MouseBinding>
        {
            new() { Gesture = "Left", Action = ActionId.PlayPause },
            new() { Gesture = "LeftDouble", Action = ActionId.Fullscreen },
            new() { Gesture = "Right", Action = ActionId.OpenCinemaMenu },
            new() { Gesture = "Middle", Action = ActionId.FavoriteAdd },
            new() { Gesture = "WheelUp", Action = ActionId.VolumeUp },
            new() { Gesture = "WheelDown", Action = ActionId.VolumeDown },
            new() { Gesture = "Alt+WheelUp", Action = ActionId.SeekForward },
            new() { Gesture = "Alt+WheelDown", Action = ActionId.SeekBackward },
            new() { Gesture = "Ctrl+WheelUp", Action = ActionId.ChannelNext },
            new() { Gesture = "Ctrl+WheelDown", Action = ActionId.ChannelPrev },
            new() { Gesture = "Shift+Middle", Action = ActionId.ResyncAudio }
        }
    };

    public static InputConfig Load(string path)
    {
        if (!File.Exists(path))
        {
            return Default();
        }

        try
        {
            var json = File.ReadAllText(path);
            var config = JsonSerializer.Deserialize<InputConfig>(json, SerializerOptions);
            if (config is not { Bindings.Count: > 0 })
            {
                return Default();
            }

            // Старый input.json не знает о новых жестах — докидываем только
            // отсутствующие привязки, пользовательские не трогаем.
            foreach (var binding in Default().Bindings)
            {
                if (!config.Bindings.Any(b =>
                        string.Equals(b.Gesture, binding.Gesture, StringComparison.OrdinalIgnoreCase)))
                {
                    config.Bindings.Add(binding);
                }
            }

            return config;
        }
        catch (JsonException)
        {
            return Default();
        }
    }

    public void Save(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, JsonSerializer.Serialize(this, SerializerOptions));
    }

    /// <summary>Найти действие по жесту.</summary>
    public ActionId Resolve(string gesture)
    {
        foreach (var binding in Bindings)
        {
            if (string.Equals(binding.Gesture, gesture, StringComparison.OrdinalIgnoreCase))
            {
                return binding.Action;
            }
        }

        return ActionId.None;
    }

    /// <summary>Переназначить жест; привязка создаётся, если её не было.</summary>
    public void Assign(string gesture, ActionId action)
    {
        var existing = Bindings.FirstOrDefault(b =>
            string.Equals(b.Gesture, gesture, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            existing.Action = action;
        }
        else
        {
            Bindings.Add(new MouseBinding { Gesture = gesture, Action = action });
        }
    }
}
