using FtdMcp.Core;

internal static class ReceiptChecks
{
    public static void Verify()
    {
        void Require(bool value, string why)
        {
            if (!value) throw new Exception("Receipt test failed: " + why);
        }
        void Rejected(Action call)
        {
            try { call(); }
            catch (ArgumentException) { return; }
            throw new Exception("Expected a rejected receipt operation.");
        }

        var memory = new ReceiptStore(null);
        Require(memory.Find("x") == null && memory.TryBegin("x","request",out var prior) && prior == null,
            "fresh operation");
        Require(!memory.TryBegin("x","request",out prior) && prior?.Status == "unknown", "unacknowledged retry");
        Rejected(() => memory.TryBegin("x","changed",out _));
        Rejected(() => memory.TryBegin(new string('a',129),"valid",out _));
        Rejected(() => memory.Save(new EditReceipt { OperationId = "never-begun" }));
        Require(memory.TryBegin("X","request",out _), "case-sensitive IDs");

        var scratch = Directory.CreateTempSubdirectory("ftdmcp-receipts-");
        try
        {
            var first = new ReceiptStore(scratch.FullName);
            var second = new ReceiptStore(scratch.FullName);
            const string id = "../out:of/folder";
            Require(first.TryBegin(id,"A",out _), "first claim");
            Require(scratch.GetFiles("*.json").Length == 1 && scratch.GetDirectories().Length == 0, "opaque filename");
            Require(!second.TryBegin(id,"A",out prior) && prior?.Status == "unknown", "reservation survives restart");
            Rejected(() => second.TryBegin(id,"B",out _));
            var receipt = new EditReceipt
            {
                OperationId = id, Actor = "host", ShipId = "ship", Status = "waiting_materials",
                Steps =
                [
                    new() { Key="one", Status="verified", Cells=[[1,2,3]], Charged=8 },
                    new() { Key="two", Status="waiting_materials" },
                    new() { Key="three", Status="submitted" }
                ]
            };
            Rejected(() => second.Save(receipt));
            first.Save(receipt);
            receipt.Steps[0].Cells[0][1] = 32;
            var copy = first.Find(id)!;
            Require(copy.Status=="waiting_materials" && copy.Steps[0].Cells[0][1]==2, "detached snapshot");
            copy.Steps[0].Status="changed";
            var restored = second.Find(id)!;
            Require(restored.Status=="unknown" && restored.Steps[0].Status=="verified" &&
                restored.Steps[0].Charged==8 && restored.Steps.Skip(1).All(s=>s.Status=="unknown"),
                "recovered work is inspectable but cannot resume");
            receipt.Status = "partial";
            receipt.Steps[1].Status = "cancelled";
            receipt.Steps[2].Status = "unknown";
            first.Save(receipt);
            Require(!second.TryBegin(id,"A",out var saved) && saved?.Status=="partial" &&
                saved.Actor=="host" && saved.Steps[1].Status=="cancelled", "final receipt persisted");
            Require(scratch.GetFiles().Length == 1, "one complete receipt after multiple saves");
            File.WriteAllText(scratch.GetFiles().Single().FullName, "{}");
            bool failedClosed = false;
            try { second.TryBegin(id,"A",out _); } catch (InvalidDataException) { failedClosed = true; }
            Require(failedClosed, "corruption cannot authorize a second write");

            int winners = 0;
            Parallel.For(0,8,_ =>
            {
                var store = new ReceiptStore(scratch.FullName);
                if (store.TryBegin("race","B",out var priorResult)) Interlocked.Increment(ref winners);
                else Require(priorResult?.Status=="unknown", "competing caller received the receipt");
            });
            Require(winners==1, "single winner across concurrent stores");
        }
        finally { scratch.Delete(recursive:true); }
    }
}
