using AMSResolver.Service;
using Xunit;

namespace AMSResolver.Service.Tests;

public sealed class ExplainErrorTests
{
    [Fact]
    public void ExplainError_RecognizesMissingParentInComponentConstruction()
    {
        const string text =
            "FK_absent: amos.ComponentConstruction cc where cc.GUID = 'D872CD28-F9FE-11F1-9687-005056AB2D77' " +
            "Нет родителя с guid_parent = 'D872CD28-F9FE-11F1-9687-005056AB2D77'";

        var (reason, action) = SqlPackageSource.ExplainError(text);

        Assert.Equal("Нет GUID родителя в справочнике «Конструкции»", reason);
        Assert.Contains("D872CD28-F9FE-11F1-9687-005056AB2D77", action);
        Assert.Contains("215 · Конструкции", action);
    }

    [Theory]
    [InlineData("FK_absent: amos.ComponentEquipment where GUID = '11111111-2222-3333-4444-555555555555' Нет родителя с guid_parentcomponentequipment = '11111111-2222-3333-4444-555555555555'",
        "Нет GUID родителя в справочнике «Оборудование»", "207 · Оборудование")]
    [InlineData("FK_absent: amos.Location where GUID = '11111111-2222-3333-4444-555555555555' Нет родителя с guid_parentlocation = '11111111-2222-3333-4444-555555555555'",
        "Нет GUID родителя в справочнике «Склады и локации»", "209 · Склады и локации")]
    [InlineData("FK_absent: amos.SpareType where GUID = '11111111-2222-3333-4444-555555555555' Нет родителя с guid_parentsparetype = '11111111-2222-3333-4444-555555555555'",
        "Нет GUID родителя в справочнике «Номенклатура»", "208 · Номенклатура")]
    [InlineData("FK_absent: amos.InstCompany where guid = '11111111-2222-3333-4444-555555555555' Нет InstCompany с GUID = '11111111-2222-3333-4444-555555555555'",
        "Нет GUID в справочнике «Организации»", "201 · Организации")]
    [InlineData("FK_absent: amos.SpareUnitCharacteristic where SpareUnitCharacteristic.GUID = '11111111-2222-3333-4444-555555555555' Нет записи в SpareUnitCharacteristic с guid = '11111111-2222-3333-4444-555555555555'",
        "Нет GUID в справочнике «Характеристики ТМЦ»", "222 · Характеристики ТМЦ")]
    [InlineData("FK_absent: amos.AmosUser where GUID = '11111111-2222-3333-4444-555555555555' Нет AmosUser с GUID = '11111111-2222-3333-4444-555555555555'",
        "Нет GUID в справочнике «Пользователи»", "210 · Пользователи")]
    [InlineData("FK_absent: amos.StockClass where StockClass.GUID = '11111111-2222-3333-4444-555555555555' Нет StockClass с guid_stockclass = '11111111-2222-3333-4444-555555555555'",
        "Нет GUID в справочнике «Группы номенклатуры»", "203 · Группы номенклатуры")]
    public void ExplainError_RecognizesAllFkAbsentPatterns(string raw, string expectedReason, string expectedChannel)
    {
        var (reason, action) = SqlPackageSource.ExplainError(raw);

        Assert.Equal(expectedReason, reason);
        Assert.Contains(expectedChannel, action);
    }

    [Fact]
    public void ExplainError_ExtractsNullFieldNameFromDatagramErrorMessage()
    {
        var (reason, action) = SqlPackageSource.ExplainError("ERROR MESSAGE: guid_organization is null!");

        Assert.Equal("Не заполнено обязательное поле (guid_organization)", reason);
        Assert.Contains("guid_organization", action);
    }
}
