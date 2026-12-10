using System.Security.Cryptography;
using System.Text;

namespace ProductionAgent.Server;

public static class EntersoftCatalog
{
    public const string ParPdsoTimDiffsId = "es-par-pdso-tim-diffs";

    private const string ParPdsoTimDiffsSql = """
SELECT SalesLines.ADCode AS ADCode,
       SalesLines.ADRegistrationDate AS ADRegistrationDate,
       SalesLines.Code3 AS Code3,
       SalesLines.Name AS Name,
       SalesLines.Code AS Code,
       SalesLines.Description AS Description,
       SalesLines.Code2 AS Code2,
       SalesLines.Quantity AS Quantity,
       SalesLines.QtyBaseMU AS QtyBaseMU,
       SalesLines.QtyAlternateMU AS QtyAlternateMU,
       SalesLines.ADCode2 AS ADCode2,
       SalesLines.QtyBaseMU1 AS QtyBaseMU1,
       SalesLines.QtyAlternateMU1 AS QtyAlternateMU1,
       SalesLines.ADCode1 AS ADCode1,
       SalesLines.QtyBaseMU2 AS QtyBaseMU2,
       SalesLines.QtyAlternateMU2 AS QtyAlternateMU2,
       SalesLines.LgnDiffBasicMU AS LgnDiffBasicMU,
       SalesLines.LgnDiffAltMU AS LgnDiffAltMU,
       SalesLines.QtyBaseMU3 AS QtyBaseMU3,
       SalesLines.QtyAlternateMU3 AS QtyAlternateMU3,
       SalesLines.ADCode3 AS ADCode3,
       SalesLines.LgnDiffBasicMU1 AS LgnDiffBasicMU1,
       SalesLines.LgnDiffAltMU1 AS LgnDiffAltMU1
FROM (
    SELECT FK_ESFILineItem_ESFIDocumentTrade.ADRegistrationDate AS ADRegistrationDate,
           FK_ESFILineItem_ESFIDocumentTrade.ADCode AS ADCode,
           FK_ESFILineItem_ESFIItem.Code AS Code,
           FK_ESFILineItem_ESFIItem.Description AS Description,
           FK_ESMMItemUnit_ESMMZMeasurementUnit.Code AS Code2,
           ESFILineItem.Quantity AS Quantity,
           ESFILineItem.QtyBaseMU AS QtyBaseMU,
           ESFILineItem.QtyAlternateMU AS QtyAlternateMU,
           FK_ESFIDocumentTrade_ESFITradeAccount.Code AS Code3,
           FK_ESFIDocumentTrade_ESFITradeAccount.Name AS Name,
           ISNULL(ESFILineItem.QtyBaseMU, 0) - ISNULL(FK_ESFILineItemFulfillment_ESFILineItem_SourceLineItem.QtyBaseMU, 0) AS LgnDiffBasicMU,
           ISNULL(ESFILineItem.QtyAlternateMU, 0) - ISNULL(FK_ESFILineItemFulfillment_ESFILineItem_SourceLineItem.QtyAlternateMU, 0) AS LgnDiffAltMU,
           FK_ESFILineItemFulfillment_ESFILineItem_SourceLineItem.QtyBaseMU AS QtyBaseMU1,
           FK_ESFILineItemFulfillment_ESFILineItem_SourceLineItem.QtyAlternateMU AS QtyAlternateMU1,
           FK_esfidocumenttrade_ESFILineItemFulfillment.ADCode AS ADCode2,
           ESFIDocumentTrade.ADCode AS ADCode1,
           FK_ESFILINEITem_ESFILineItemFulfillment.QtyBaseMU AS QtyBaseMU2,
           FK_ESFILINEITem_ESFILineItemFulfillment.QtyAlternateMU AS QtyAlternateMU2,
           FK_ESFILineItem_ESFILineItemFulfillment1.QtyBaseMU AS QtyBaseMU3,
           FK_ESFILineItem_ESFILineItemFulfillment1.QtyAlternateMU AS QtyAlternateMU3,
           FK_ESFILineItem_ESFIDocumentTrade1.ADCode AS ADCode3,
           ISNULL(ESFILineItem.QtyBaseMU, 0) - ISNULL(FK_ESFILineItem_ESFILineItemFulfillment1.QtyBaseMU, 0) AS LgnDiffBasicMU1,
           ISNULL(ESFILineItem.QtyAlternateMU, 0) - ISNULL(FK_ESFILineItem_ESFILineItemFulfillment1.QtyAlternateMU, 0) AS LgnDiffAltMU1
    FROM dbo.ESFILineItem AS ESFILineItem
         LEFT JOIN dbo.ESFIItem AS FK_ESFILineItem_ESFIItem
           ON ESFILineItem.fItemGID = FK_ESFILineItem_ESFIItem.GID
         INNER JOIN dbo.ESFIDocumentTrade AS FK_ESFILineItem_ESFIDocumentTrade
           ON ESFILineItem.fDocumentGID = FK_ESFILineItem_ESFIDocumentTrade.GID
         LEFT JOIN dbo.ESMMItemMU AS FK_ESFILineItem_ESMMItemMU
           ON ESFILineItem.fItemMUGID = FK_ESFILineItem_ESMMItemMU.GID
         LEFT JOIN dbo.ESFILineItemFulfillment AS FK_ESFILineItemFulfillment_ESFILineItem_TargetLineItem1
           ON ESFILineItem.GID = FK_ESFILineItemFulfillment_ESFILineItem_TargetLineItem1.fTargetLineItemGID
         LEFT JOIN dbo.ESFIDocumentType AS FK_ESFIDocumentTrade_ESFIDocumentType
           ON FK_ESFILineItem_ESFIDocumentTrade.fADDocumentTypeGID = FK_ESFIDocumentTrade_ESFIDocumentType.GID
         LEFT JOIN dbo.ESMMZMeasurementUnit AS FK_ESMMItemUnit_ESMMZMeasurementUnit
           ON FK_ESFILineItem_ESMMItemMU.fMUCode = FK_ESMMItemUnit_ESMMZMeasurementUnit.Code
         INNER JOIN dbo.ESFITradeAccount AS FK_ESFIDocumentTrade_ESFITradeAccount
           ON FK_ESFILineItem_ESFIDocumentTrade.fTradeAccountGID = FK_ESFIDocumentTrade_ESFITradeAccount.GID
         LEFT JOIN dbo.ESFILineItem AS FK_ESFILineItemFulfillment_ESFILineItem_SourceLineItem
           ON FK_ESFILineItemFulfillment_ESFILineItem_TargetLineItem1.fSourceLineItemGID = FK_ESFILineItemFulfillment_ESFILineItem_SourceLineItem.GID
         LEFT JOIN dbo.ESFIDocumentTrade AS FK_esfidocumenttrade_ESFILineItemFulfillment
           ON FK_ESFILineItemFulfillment_ESFILineItem_TargetLineItem1.fSourceDocumentGID = FK_esfidocumenttrade_ESFILineItemFulfillment.GID
         LEFT JOIN dbo.ESFILineItemFulfillment AS FK_esfilineitemfulfillment_ESFILineItem
           ON FK_ESFILineItemFulfillment_ESFILineItem_SourceLineItem.GID = FK_esfilineitemfulfillment_ESFILineItem.fTargetLineItemGID
         LEFT JOIN dbo.ESFIDocumentTrade AS ESFIDocumentTrade
           ON FK_esfilineitemfulfillment_ESFILineItem.fSourceDocumentGID = ESFIDocumentTrade.GID
         LEFT JOIN dbo.ESFILineItem AS FK_ESFILINEITem_ESFILineItemFulfillment
           ON FK_esfilineitemfulfillment_ESFILineItem.fSourceLineItemGID = FK_ESFILINEITem_ESFILineItemFulfillment.GID
         LEFT JOIN dbo.ESFILineItemFulfillment AS FK_ESFILINEitemfulfillment_ESFILineItem1
           ON FK_ESFILINEITem_ESFILineItemFulfillment.GID = FK_ESFILINEitemfulfillment_ESFILineItem1.fTargetLineItemGID
         INNER JOIN dbo.ESFILineItem AS FK_ESFILineItem_ESFILineItemFulfillment1
           ON FK_ESFILINEitemfulfillment_ESFILineItem1.fSourceLineItemGID = FK_ESFILineItem_ESFILineItemFulfillment1.GID
         LEFT JOIN dbo.ESFIDocumentTrade AS FK_ESFILineItem_ESFIDocumentTrade1
           ON FK_ESFILineItem_ESFILineItemFulfillment1.fDocumentGID = FK_ESFILineItem_ESFIDocumentTrade1.GID
    WHERE FK_ESFILineItem_ESFIDocumentTrade.ADRegistrationDate >= @From
      AND FK_ESFILineItem_ESFIDocumentTrade.ADRegistrationDate < @To
      AND ESFILineItem.fCompanyCode = N'001'
      AND (FK_ESFILineItem_ESFIDocumentTrade.TradeAccountType = 0 OR FK_ESFILineItem_ESFIDocumentTrade.TradeAccountType = 2)
      AND FK_ESFILineItem_ESFIDocumentTrade.ADCancelState = N'0'
) AS SalesLines
ORDER BY SalesLines.ADRegistrationDate, SalesLines.ADCode2, SalesLines.Code3, SalesLines.Code;
""";

    public static LibraryEntry ParPdsoTimDiffs { get; } = new(
        Guid.Parse("e5000001-0000-4000-8000-000000000001"),
        "query",
        "Διαφορές μεταξύ ΠΑΡ-ΠΔΣΟ-ΤΙΜ",
        "Συσχετίζει παραστατικά πώλησης/διακίνησης (ΤΙΜ/ΠΔΣ), ενδιάμεσα παραστατικά αποστολής (ΠΔΣΟ/ΕΑΠ) και αρχικές παραγγελίες (ΠΑΡ) για την επιλεγμένη ημερομηνία, υπολογίζοντας τις διαφορές ποσοτήτων στη βασική και εναλλακτική μονάδα μέτρησης.",
        ParPdsoTimDiffsSql,
        "@From, @To (αυτόματα από την επιλεγμένη ημερομηνία), εταιρεία N'001', μη ακυρωμένα παραστατικά πελατών.",
        "Ανά γραμμή είδους: κωδικοί ΠΑΡ/ΠΔΣΟ/ΠΔΣ, ποσότητες βασικής & εναλλακτικής ΜΜ σε κάθε στάδιο και διαφορές ΠΩΛ–ΠΔΣ / ΠΩΛ–ΠΑΡ.",
        "Αφορά γραμμές με αλυσίδα συσχέτισης έως την παραγγελία ΠΑΡ (ESFILineItemFulfillment).",
        "Entersoft Preset · Αλυσίδα ΠΑΡ-ΠΔΣΟ-ΤΙΜ",
        new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero),
        true);

    public static IReadOnlyList<(string Id, LibraryEntry Entry)> All { get; } = Array.AsReadOnly(new[]
    {
        (ParPdsoTimDiffsId, ParPdsoTimDiffs)
    });

    public static string Revision { get; } = Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(ParPdsoTimDiffsSql + "\n" + ParPdsoTimDiffs.Content)))[..12];

    public static LibraryEntry? TryGetPreset(string? operation) =>
        All.FirstOrDefault(x => string.Equals(x.Id, operation, StringComparison.Ordinal)).Entry;
}
