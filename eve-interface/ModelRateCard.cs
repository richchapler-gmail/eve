using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using maas.Data;
using maas.Deploy;

namespace maas;

// One catalog model as Configure's Models group draws it: which model, who sells it, its four editable prices, and the minutiae behind Details.
public sealed class ModelRateCard
{
    public ModelRateCard(ModelRateSetting setting, IReadOnlyList<DeploySetting> prices, string lastUpdatedLine)
    {
        Setting = setting ?? throw new ArgumentNullException(nameof(setting));
        Prices = prices;
        LastUpdatedLine = lastUpdatedLine;
    }

    public ModelRateSetting Setting { get; }

    public string DisplayName => Setting.Model.DisplayName;

    public string ModelIdLine => $"{Setting.Model.Vendor} · {Setting.Model.Model}";

    public IReadOnlyList<DeploySetting> Prices { get; }

    public string PriceUnit => ModelRateCards.PriceUnit;

    public string LastUpdatedLine { get; }

    public string ProblemText => Setting.Problem is null ? string.Empty : ModelRateCards.Origin(Setting);

    public Visibility ProblemVisibility => Setting.Problem is null ? Visibility.Collapsed : Visibility.Visible;

    public string DetailsText => string.Join(Environment.NewLine, ModelRateCards.Details(Setting));
}
