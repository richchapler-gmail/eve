using System.Collections.Generic;


namespace maas.Deploy;

// Two settings rendered side by side, so a box that needs two values costs one line rather than two.
// Pairing happens in one grid with matching star columns, the only way both halves line up at any window width.
public sealed class DeploySettingPair
{
    public DeploySettingPair(DeploySetting left, DeploySetting right)
    {
        Left = left;
        Right = right;
    }

    public DeploySetting Left { get; }

    public DeploySetting Right { get; }

    public static IEnumerable<DeploySettingPair> Pair(IEnumerable<DeploySetting> settings)
    {
        DeploySetting? pending = null;

        foreach (DeploySetting setting in settings)
        {
            if (pending == null)
            {
                pending = setting;
                continue;
            }

            yield return new DeploySettingPair(pending, setting);
            pending = null;
        }

        if (pending != null)
            yield return new DeploySettingPair(pending, DeploySetting.Blank(pending.FontSize));
    }
}
