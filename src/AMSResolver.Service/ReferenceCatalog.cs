using System.Text.Json;

namespace AMSResolver.Service;

public sealed record ReferenceCatalogItem(
    string Keyword,
    string AmosTable,
    string EntityName,
    string TargetChannelId,
    string TargetChannelLabel);

public static class ReferenceCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static volatile ReferenceCatalogItem[]? active;

    public static IReadOnlyList<ReferenceCatalogItem> Current => active ?? DefaultItems;

    public static void LoadFromDirectory(string? routesDirectory)
    {
        if (string.IsNullOrWhiteSpace(routesDirectory))
            return;
        var path = Path.Combine(routesDirectory, "reference-catalog.json");
        if (!File.Exists(path))
            return;
        try
        {
            var items = JsonSerializer.Deserialize<ReferenceCatalogItem[]>(File.ReadAllText(path), JsonOptions);
            if (items is { Length: > 0 })
            {
                var valid = items.Where(i =>
                    !string.IsNullOrWhiteSpace(i.Keyword) &&
                    !string.IsNullOrWhiteSpace(i.AmosTable) &&
                    !string.IsNullOrWhiteSpace(i.EntityName) &&
                    !string.IsNullOrWhiteSpace(i.TargetChannelId) &&
                    !string.IsNullOrWhiteSpace(i.TargetChannelLabel)).ToArray();
                if (valid.Length > 0)
                    active = valid;
            }
        }
        catch
        {
            // Keep built-in defaults if config file is malformed
        }
    }

    public static readonly ReferenceCatalogItem[] DefaultItems =
    [
        new("SparePartLog", "SparePartLog", "Движения ТМЦ", "216_SPAREPARTLOG-GDP-TOIR", "216 · Движения ТМЦ (1С → ТОиР)"),
        new("recorder_guid", "SparePartLog", "Движения ТМЦ", "216_SPAREPARTLOG-GDP-TOIR", "216 · Движения ТМЦ (1С → ТОиР)"),
        new("ComponentConstruction", "ComponentConstruction", "Конструкции", "215_COMPONENTCONSTRUCTION-GDP-TOIR", "215 · Конструкции (1С → ТОиР)"),
        new("ComponentType", "ComponentType", "Конструкции", "215_COMPONENTCONSTRUCTION-GDP-TOIR", "215 · Конструкции (1С → ТОиР)"),
        new("guid_compconstruction", "ComponentConstruction", "Конструкции", "215_COMPONENTCONSTRUCTION-GDP-TOIR", "215 · Конструкции (1С → ТОиР)"),
        new("guid_compconstr", "ComponentConstruction", "Конструкции", "215_COMPONENTCONSTRUCTION-GDP-TOIR", "215 · Конструкции (1С → ТОиР)"),
        new("ComponentEquipment", "ComponentEquipment", "Оборудование", "207_COMPONENTEQUIPMENT-GDP-TOIR", "207 · Оборудование (1С → ТОиР)"),
        new("guid_parentcomponentequipment", "ComponentEquipment", "Оборудование", "207_COMPONENTEQUIPMENT-GDP-TOIR", "207 · Оборудование (1С → ТОиР)"),
        new("ComponentUnit", "ComponentUnit", "Оборудование", "207_COMPONENTEQUIPMENT-GDP-TOIR", "207 · Оборудование (1С → ТОиР)"),
        new("guid_componentequipment", "ComponentEquipment", "Оборудование", "207_COMPONENTEQUIPMENT-GDP-TOIR", "207 · Оборудование (1С → ТОиР)"),
        new("guid_comp_equipment", "ComponentEquipment", "Оборудование", "207_COMPONENTEQUIPMENT-GDP-TOIR", "207 · Оборудование (1С → ТОиР)"),
        new("ComponentAsset", "ComponentAsset", "Основные средства", "206_COMPONENTASSET-GDP-TOIR", "206 · Основные средства (1С → ТОиР)"),
        new("guid_parentcomponentasset", "ComponentAsset", "Основные средства", "206_COMPONENTASSET-GDP-TOIR", "206 · Основные средства (1С → ТОиР)"),
        new("guid_componentasset", "ComponentAsset", "Основные средства", "206_COMPONENTASSET-GDP-TOIR", "206 · Основные средства (1С → ТОиР)"),
        new("SpareUnitCharacteristic", "SpareUnitCharacteristic", "Характеристики ТМЦ", "222_CHARACTERISTICTMC_GDP_TOIR", "222 · Характеристики ТМЦ (1С → ТОиР)"),
        new("SpareUnitQuality", "SpareUnitQuality", "Качество ТМЦ", "223_QUALITYTMC_GDP_TOIR", "223 · Качество ТМЦ (1С → ТОиР)"),
        new("SpareType", "SpareType", "Номенклатура", "208_NOMENCLATURA-GDP-TOIR", "208 · Номенклатура (1С → ТОиР)"),
        new("SpareUnit", "SpareType", "Номенклатура", "208_NOMENCLATURA-GDP-TOIR", "208 · Номенклатура (1С → ТОиР)"),
        new("guid_parentsparetype", "SpareType", "Номенклатура", "208_NOMENCLATURA-GDP-TOIR", "208 · Номенклатура (1С → ТОиР)"),
        new("guid_sparetype", "SpareType", "Номенклатура", "208_NOMENCLATURA-GDP-TOIR", "208 · Номенклатура (1С → ТОиР)"),
        new("guid_nomen", "SpareType", "Номенклатура", "208_NOMENCLATURA-GDP-TOIR", "208 · Номенклатура (1С → ТОиР)"),
        new("guid_owner", "SpareType", "Номенклатура", "208_NOMENCLATURA-GDP-TOIR", "208 · Номенклатура (1С → ТОиР)"),
        new("Location", "Location", "Склады и локации", "209_LOCATION-GDP-TOIR", "209 · Склады и локации (1С → ТОиР)"),
        new("guid_parentlocation", "Location", "Склады и локации", "209_LOCATION-GDP-TOIR", "209 · Склады и локации (1С → ТОиР)"),
        new("guid_location", "Location", "Склады и локации", "209_LOCATION-GDP-TOIR", "209 · Склады и локации (1С → ТОиР)"),
        new("DepartmentSection", "DepartmentSection", "Подразделения", "204_DEPARTMENTSECTION-GDP-TOIR", "204 · Подразделения (1С → ТОиР)"),
        new("Department", "DepartmentSection", "Подразделения", "204_DEPARTMENTSECTION-GDP-TOIR", "204 · Подразделения (1С → ТОиР)"),
        new("guid_dep", "DepartmentSection", "Подразделения", "204_DEPARTMENTSECTION-GDP-TOIR", "204 · Подразделения (1С → ТОиР)"),
        new("guid_dept", "DepartmentSection", "Подразделения", "204_DEPARTMENTSECTION-GDP-TOIR", "204 · Подразделения (1С → ТОиР)"),
        new("CompanySection", "CompanySection", "Подразделения организаций", "103_COMPANYSECTION-ZUP-TOIR", "103 / 213 · Подразделения организаций"),
        new("InstCompany", "InstCompany", "Организации", "201_COMPANY-GDP-TOIR", "201 · Организации (1С → ТОиР)"),
        new("Address", "InstCompany", "Организации", "201_COMPANY-GDP-TOIR", "201 · Организации (1С → ТОиР)"),
        new("guid_work", "InstCompany", "Организации", "201_COMPANY-GDP-TOIR", "201 · Организации (1С → ТОиР)"),
        new("company_guid", "InstCompany", "Организации", "201_COMPANY-GDP-TOIR", "201 · Организации (1С → ТОиР)"),
        new("guid_organization", "InstCompany", "Организации", "201_COMPANY-GDP-TOIR", "201 · Организации (1С → ТОиР)"),
        new("AmosUser", "AmosUser", "Пользователи", "210_USERS-GDP-TOIR", "210 · Пользователи (1С → ТОиР)"),
        new("Users", "AmosUser", "Пользователи", "210_USERS-GDP-TOIR", "210 · Пользователи (1С → ТОиР)"),
        new("guid_user", "AmosUser", "Пользователи", "210_USERS-GDP-TOIR", "210 · Пользователи (1С → ТОиР)"),
        new("loggedby_guid", "AmosUser", "Пользователи", "210_USERS-GDP-TOIR", "210 · Пользователи (1С → ТОиР)"),
        new("Employee", "Employee", "Сотрудники", "101_SOTRUDNIKI-ZUP-TOIR", "101 · Сотрудники (ЗУП → ТОиР)"),
        new("id_1c_zup", "Employee", "Сотрудники", "101_SOTRUDNIKI-ZUP-TOIR", "101 · Сотрудники (ЗУП → ТОиР)"),
        new("guid_worker", "Employee", "Сотрудники", "101_SOTRUDNIKI-ZUP-TOIR", "101 · Сотрудники (ЗУП → ТОиР)"),
        new("guid_executor", "Employee", "Сотрудники", "101_SOTRUDNIKI-ZUP-TOIR", "101 · Сотрудники (ЗУП → ТОиР)"),
        new("guid_customer", "Employee", "Сотрудники", "101_SOTRUDNIKI-ZUP-TOIR", "101 · Сотрудники (ЗУП → ТОиР)"),
        new("Rank", "Rank", "Должности", "102_RANK-ZUP-TOIR", "102 · Должности (ЗУП → ТОиР)"),
        new("guid_pos", "Rank", "Должности", "102_RANK-ZUP-TOIR", "102 · Должности (ЗУП → ТОиР)"),
        new("WorkOrder", "WorkOrder", "Наряды", "217_WORKORDER-TOIR-GDP", "217 · Наряды (ТОиР → 1С)"),
        new("WorkShift", "WorkShift", "Рабочие смены", "211_WORKSHIFT-GDP-TOIR", "211 · Рабочие смены (1С → ТОиР)"),
        new("guid_workshift", "WorkShift", "Рабочие смены", "211_WORKSHIFT-GDP-TOIR", "211 · Рабочие смены (1С → ТОиР)"),
        new("Unit", "Unit", "Единицы измерения", "205_UNIT-GDP-TOIR", "205 · Единицы измерения (1С → ТОиР)"),
        new("guid_unit", "Unit", "Единицы измерения", "205_UNIT-GDP-TOIR", "205 · Единицы измерения (1С → ТОиР)"),
        new("StockClass", "StockClass", "Группы номенклатуры", "203_NOMENCLATURAGROUP-GDP-TOIR", "203 · Группы номенклатуры (1С → ТОиР)"),
        new("guid_stockclass", "StockClass", "Группы номенклатуры", "203_NOMENCLATURAGROUP-GDP-TOIR", "203 · Группы номенклатуры (1С → ТОиР)"),
        new("QACode", "QACode", "Виды номенклатуры", "202_NOMENCLATURAVID-GDP-TOIR", "202 · Виды номенклатуры (1С → ТОиР)"),
        new("guid_qacode", "QACode", "Виды номенклатуры", "202_NOMENCLATURAVID-GDP-TOIR", "202 · Виды номенклатуры (1С → ТОиР)"),
        new("characteristic", "SpareUnitCharacteristic", "Характеристики ТМЦ", "222_CHARACTERISTICTMC_GDP_TOIR", "222 · Характеристики ТМЦ (1С → ТОиР)"),
        new("quality", "SpareUnitQuality", "Качество ТМЦ", "223_QUALITYTMC_GDP_TOIR", "223 · Качество ТМЦ (1С → ТОиР)"),
    ];
}
