namespace Metaphor.FieldCombat.Api;

public interface IFieldVisualSettings
{
    public const int MinimumMenuOpacity = 15;
    public const int DefaultMenuOpacity = 30;

    bool SetMenuOpacity(bool enabled);
    bool SetMenuOpacity(int? percentage) => percentage switch
    {
        null or 100 => SetMenuOpacity(false),
        DefaultMenuOpacity => SetMenuOpacity(true),
        _ => false,
    };
}
