namespace AMSResolver.Service;

public static class ChannelHealth
{
    public const string Ok = "ok";
    public const string Error = "error";
    public const string Warn = "warn";
    public const string Disabled = "disabled";
    public const string Unknown = "unknown";

    public static (string Status, string Label) Evaluate(
        bool inCatalog,
        bool hasFilter,
        bool? isDisabled,
        bool configurationConflict,
        long unresolvedPackageErrors,
        long intakeErrors,
        long packages,
        long pendingPackages)
    {
        if (configurationConflict)
            return (Warn, "Конфликт настроек");
        if (isDisabled == true)
            return (Disabled, "Не контролируется");
        if (unresolvedPackageErrors > 0 || intakeErrors > 0)
            return (Error, unresolvedPackageErrors > 0 && intakeErrors > 0
                ? "Ошибки пакетов и приёма"
                : unresolvedPackageErrors > 0
                    ? "Ошибка обработки"
                    : "Ошибка приёма");
        if (!inCatalog && !hasFilter)
            return (Unknown, "Нет данных");
        if (pendingPackages > 0)
            return (Warn, "Есть очередь");
        if (packages == 0)
            return (Unknown, "Нет пакетов");
        return (Ok, "В норме");
    }
}
