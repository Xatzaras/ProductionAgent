using ProductionAgent;

namespace ProductionAgent.Server;

public static class Coverage
{
    public static Report Calculate(Guid id, string operation, Snapshot data, string router)
    {
        if (!Operations.Valid(operation)) throw new ArgumentException("Unknown operation.");
        Validate(data);
        var warnings = new List<string>(data.Warnings);
        if (data.SourceUpdatedAt is null)
            warnings.Add("Ο χρόνος ανανέωσης της πηγής δεν είναι γνωστός. Η ώρα ανάκτησης δεν αποδεικνύει πόσο πρόσφατα είναι τα δεδομένα.");
        else if (DateTimeOffset.UtcNow - data.SourceUpdatedAt > TimeSpan.FromMinutes(15))
            warnings.Add("Η τελευταία ενημέρωση της πηγής είναι παλαιότερη από 15 λεπτά. Επιβεβαιώστε την πριν αποφασίσετε.");
        var stocks = data.Stocks.ToDictionary(x => (x.ItemId, x.Unit));
        var demands = data.Demands.GroupBy(x => (x.ItemId, x.Unit)).ToDictionary(g => g.Key, g => g.ToList());
        var keys = operation == "stock" || !data.CoverageReady
            ? stocks.Keys.ToList() : demands.Keys.ToList();
        var rows = new List<CoverageRow>();
        foreach (var key in keys)
        {
            stocks.TryGetValue(key, out var stock);
            demands.TryGetValue(key, out var lines);
            decimal? requested = data.CoverageReady ? lines?.Sum(x => x.Quantity) ?? 0 : null;
            decimal? shortage = stock is not null && requested is not null
                ? Math.Max(0, requested.Value - stock.Quantity) : null;
            var state = requested is null || stock is null ? "unknown" : shortage > 0 ? "shortage" : "covered";
            rows.Add(new(key.ItemId, stock?.Code ?? key.ItemId, stock?.Description ?? "Χωρίς εγγραφή αποθέματος",
                key.Unit, stock?.Quantity, requested, shortage, state,
                lines?.Select(x => x.OrderNumber).Distinct().ToArray() ?? []));
        }
        string summary;
        if (operation == "stock") summary = $"Βρέθηκαν {rows.Count} εγγραφές είδους / μονάδας στον χώρο {Warehouses.Label(data.Scope.StoreId)}. {data.StockMeaning}";
        else if (!data.CoverageReady) summary = "Δεν μπορεί να υπολογιστεί επάρκεια: λείπει επαληθευμένη εκκρεμής ζήτηση ή ο ορισμός διαθέσιμου αποθέματος. Εμφανίζεται μόνο το υπόλοιπο.";
        else if (rows.Count == 0) summary = "Δεν βρέθηκε εκκρεμής ζήτηση στο επιλεγμένο πεδίο ελέγχου.";
        else summary = $"Από {rows.Count} συνδυασμούς είδους / μονάδας, {rows.Count(x => x.Status == "covered")} καλύπτονται, {rows.Count(x => x.Status == "shortage")} παρουσιάζουν έλλειψη και {rows.Count(x => x.Status == "unknown")} δεν μπορούν να αξιολογηθούν. Οι παραγγελίες του πίνακα διεκδικούν το ίδιο απόθεμα· δεν έχει γίνει κατανομή προτεραιότητας.";
        if (operation == "shortages" && data.CoverageReady) rows = rows.Where(x => x.Status != "covered").ToList();
        if (data.Source == "Demo") summary = "ΔΟΚΙΜΑΣΤΙΚΑ ΔΕΔΟΜΕΝΑ — " + summary;
        return new(id, operation, data.Scope, data.Source, data.RetrievedAt, data.SourceUpdatedAt,
            summary, data.CoverageReady, rows, warnings, router);
    }

    public static void Validate(Snapshot data)
    {
        if (data.Stocks is null || data.Demands is null || data.Warnings is null || data.Scope is null)
            throw new ArgumentException("Incomplete snapshot.");
        if (data.Stocks.Count > 10000 || data.Demands.Count > 20000)
            throw new ArgumentException("Result is too large; narrow the scope.");
        if (data.Stocks.Any(x => string.IsNullOrWhiteSpace(x.ItemId) || string.IsNullOrWhiteSpace(x.Unit)) ||
            data.Demands.Any(x => string.IsNullOrWhiteSpace(x.ItemId) || string.IsNullOrWhiteSpace(x.Unit) || string.IsNullOrWhiteSpace(x.LineId) || x.Quantity < 0))
            throw new ArgumentException("Invalid identifiers, units or demand quantities.");
        if (data.Stocks.GroupBy(x => (x.ItemId, x.Unit)).Any(g => g.Count() > 1))
            throw new ArgumentException("Duplicate stock key. Stock must not repeat per order line.");
        if (data.Demands.GroupBy(x => x.LineId).Any(g => g.Count() > 1))
            throw new ArgumentException("Duplicate demand line.");
        if (data.RetrievedAt > DateTimeOffset.UtcNow.AddMinutes(2) || data.RetrievedAt < DateTimeOffset.UtcNow.AddMinutes(-5))
            throw new ArgumentException("Snapshot retrieval time is invalid or stale.");
        if (data.SourceUpdatedAt > data.RetrievedAt.AddMinutes(2))
            throw new ArgumentException("Source timestamp is in the future.");
    }
}
