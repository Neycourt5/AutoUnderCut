using System.Text.Json;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>
/// The general pricing rule applies to everything without pricing of its own. Every
/// purchase used to copy the rule into the item, so later changes of it never reached
/// anything that had been bought once.
/// </summary>
public sealed class GeneralPricingRuleTests
{
    private const uint Potion = 49234, Dye = 13114;

    [Fact]
    public void AChangeOfTheGeneralRuleReachesBoughtStockAndItsCostFloorStays()
    {
        var config = new Configuration();
        config.PerItemRules[Potion] = Bought(cost: 1_000);
        config.GlobalRule.UndercutAmount = 25;
        config.GlobalRule.Rounding = PriceRoundingMode.EndIn99;

        var rule = config.GetEffectiveRule(Potion);
        Assert.Equal((25u, PriceRoundingMode.EndIn99), (rule.UndercutAmount, rule.Rounding));
        Assert.Equal((1_000u, 99u, 1_100u), (rule.CostBasis, rule.CostBasisUnits, rule.AcquisitionFloor));
        Assert.True(PositionCostPolicy.MinimumListingPrice(rule, new FeeModel(5, 5)) >= 1_053);
        // The caller works on a copy.
        rule.UndercutAmount = 1;
        Assert.Equal(25u, config.GlobalRule.UndercutAmount);
    }

    [Fact]
    public void PricingOfItsOwnStartsFromTheGeneralRuleAndLeavesTheCostAloneBothWays()
    {
        var config = new Configuration();
        config.GlobalRule.MinimumMarginPercent = 10m;
        config.PerItemRules[Potion] = Bought(cost: 1_000);

        config.SetOwnPricing(Potion, true);
        config.PerItemRules[Potion].UndercutAmount = 50;
        config.GlobalRule.UndercutAmount = 3;
        var own = config.GetEffectiveRule(Potion);
        Assert.Equal((50u, 10m, 1_000u, false), (own.UndercutAmount, own.MinimumMarginPercent, own.CostBasis, own.FollowsGeneralRule));

        config.SetOwnPricing(Potion, false);
        var general = config.GetEffectiveRule(Potion);
        Assert.Equal((3u, 1_000u, 99u), (general.UndercutAmount, general.CostBasis, general.CostBasisUnits));

        // Without a cost there is nothing left to remember about the item.
        config.SetOwnPricing(Dye, true);
        config.SetOwnPricing(Dye, false);
        Assert.False(config.PerItemRules.ContainsKey(Dye));
        config.SetOwnPricing(Dye, false);
        Assert.False(config.PerItemRules.ContainsKey(Dye));
    }

    [Fact]
    public void AGeneralMinimumStillCoversWhatWasBoughtBeforeTheUpgrade()
    {
        // Version 46 clears the minimums old versions wrote into each item, and with them
        // the general minimum that had been copied there.
        var config = new Configuration { Version = 44 };
        config.GlobalRule.MinimumPrice = 5_000;
        config.PerItemRules[Potion] = config.GlobalRule.Clone();
        config.PerItemRules[Dye] = config.GlobalRule.Clone();
        config.PerItemRules[Dye].MinimumPrice = 7_000;
        config.PerItemRules[Dye].UndercutAmount = 10;

        config.Normalize();

        Assert.Equal(5_000u, config.GetEffectiveRule(Potion).MinimumPrice);
        config.GlobalRule.MinimumPrice = 6_000;
        Assert.Equal(6_000u, config.GetEffectiveRule(Potion).MinimumPrice);
        // One with pricing of its own keeps it. Its minimum can be put back by hand.
        Assert.Equal((10u, 1u), (config.GetEffectiveRule(Dye).UndercutAmount, config.GetEffectiveRule(Dye).MinimumPrice));
        config.RestoreLegacyMinimums();
        Assert.Equal(7_000u, config.GetEffectiveRule(Dye).MinimumPrice);
    }

    [Fact]
    public void AMinimumTypedAfterTheUpgradeIsNotTakenForAClearedOne()
    {
        var config = new Configuration { Version = 48 };
        config.PerItemRules[Potion] = new PricingRule { MinimumPrice = 9_000 };
        config.ClearedLegacyMinimums[Potion] = new() { MinimumPrice = 4_000 };
        config.Normalize();
        Assert.Equal(9_000u, config.GetEffectiveRule(Potion).MinimumPrice);
    }

    [Fact]
    public void UpgradingTurnsUnchangedCopiesIntoCostRecordsAndKeepsRealExceptions()
    {
        var config = new Configuration { Version = 48 };
        config.GlobalRule.UndercutAmount = 2;
        config.PerItemRules[Potion] = config.GlobalRule.Clone();
        (config.PerItemRules[Potion].CostBasis, config.PerItemRules[Potion].CostBasisUnits) = (1_000, 99);
        config.PerItemRules[Dye] = new PricingRule { UndercutAmount = 2, MinimumPrice = 39_000, ApplyMinimumPriceToPurchasedStock = true };

        config.Normalize();

        Assert.Equal(new Configuration().Version, config.Version);
        Assert.True(config.PerItemRules[Potion].FollowsGeneralRule);
        Assert.False(config.PerItemRules[Dye].FollowsGeneralRule);
        config.GlobalRule.UndercutAmount = 7;
        Assert.Equal((7u, 1_000u), (config.GetEffectiveRule(Potion).UndercutAmount, config.GetEffectiveRule(Potion).CostBasis));
        Assert.Equal((2u, 39_000u), (config.GetEffectiveRule(Dye).UndercutAmount, config.GetEffectiveRule(Dye).MinimumPrice));

        // Only the upgrade decides this. A copy made on purpose later stays one.
        config.SetOwnPricing(Potion, true);
        config.Normalize();
        Assert.False(config.PerItemRules[Potion].FollowsGeneralRule);
    }

    [Fact]
    public void AnUpgradeFromAnOldFileFreesEveryRuleThatOnlyDifferedByAnAutomaticMinimum()
    {
        var config = new Configuration { Version = 44 };
        // Written by a purchase in an old version: the general rule, a cost and a minimum nobody asked for.
        config.PerItemRules[Potion] = new() { MinimumPrice = 5_930, MinimumMarginPercent = 20m, CostBasis = 3_882, CostBasisUnits = 764, AcquisitionFloor = 4_088 };
        config.Normalize();

        Assert.True(config.PerItemRules[Potion].FollowsGeneralRule);
        var rule = config.GetEffectiveRule(Potion);
        Assert.Equal((1u, 0m, 3_882u), (rule.MinimumPrice, rule.MinimumMarginPercent, rule.CostBasis));

        // Putting the old minimum back is a wish for that one item.
        Assert.Equal(1, config.RestoreLegacyMinimums());
        Assert.False(config.PerItemRules[Potion].FollowsGeneralRule);
        rule = config.GetEffectiveRule(Potion);
        Assert.Equal((5_930u, 20m, 3_882u), (rule.MinimumPrice, rule.MinimumMarginPercent, rule.CostBasis));
    }

    [Fact]
    public void TheMarkSurvivesTheSettingsFile()
    {
        var config = new Configuration();
        config.PerItemRules[Potion] = Bought(cost: 1_000);
        var read = JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(config))!;
        read.Normalize();
        Assert.True(read.PerItemRules[Potion].FollowsGeneralRule);
        Assert.Equal(1_000u, read.GetEffectiveRule(Potion).CostBasis);
    }

    private static PricingRule Bought(uint cost) =>
        new() { FollowsGeneralRule = true, CostBasis = cost, CostBasisUnits = 99, AcquisitionFloor = cost + 100 };
}
