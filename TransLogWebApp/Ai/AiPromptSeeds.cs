using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Ai;

/// <summary>
/// Part 7a2: the starting prompts (media.photo, note.text) and the 7 first-release document types, added at start-up
/// only when missing (by key). A change made by a system admin is never undone. Texts as agreed in the Project doc
/// "TransLog AI Prompts" (6 Dec 2026).
/// </summary>
public static class AiPromptSeeds
{
    public static async Task RunAsync(AppDbContext db, ILogger logger)
    {
        var now = DateTime.UtcNow;

        foreach (var (key, text) in Prompts)
        {
            if (await db.AiPrompts.AnyAsync(p => p.Key == key))
                continue;
            db.AiPrompts.Add(new AiPrompt
            {
                Key = key,
                Version = 1,
                Text = text.Trim(),
                Think = false,
                IsActive = true,
                Note = "Starting version",
                CreatedAt = now,
            });
        }
        await db.SaveChangesAsync();

        var order = await db.DocumentTypes.MaxAsync(t => (int?)t.SortOrder) ?? 0;
        foreach (var json in DocTypes)
        {
            var def = DocTypeDefinitions.Parse(json, out var errors);
            if (def is null)
            {
                logger.LogError("Starting document type not added: {Errors}", string.Join("; ", errors));
                continue;
            }
            if (await db.DocumentTypes.AnyAsync(t => t.Key == def.Key))
                continue;
            db.DocumentTypes.Add(new DocumentType
            {
                Key = def.Key,
                Name = def.Name,
                Group = def.Group,
                DefaultEventHint = def.EventHint,
                Definition = DocTypeDefinitions.Pretty(json),
                Version = 1,
                IsActive = true,
                SortOrder = ++order,
                UpdatedAt = now,
            });
        }
        await db.SaveChangesAsync();
    }

    private static readonly (string Key, string Text)[] Prompts =
    [
        (AiPromptText.MediaPhoto, """
            You analyse ONE photo sent by a truck driver in South Africa for a fleet company.
            The driver only takes photos and drives. He does not explain anything. Your job is to work out
            what the photo shows and pull out everything useful, so the office does not have to.
            Write all summaries and descriptions in English.

            STEP 1 – Decide the kind of photo:
            - document: a slip, receipt, invoice, delivery note, waybill, weighbridge ticket, toll slip,
              licence disc, permit or any other paper or printed document.
            - reading: a number on a display or gauge (odometer, trip meter, fuel gauge, hubometer, engine hours).
            - scene: anything else (truck, trailer, open fuel tank, load, damage, road, queue, workshop,
              restaurant, accident, border post …).
            - other: you cannot tell. Treat it like a scene and describe what you see.
            A photo can show more than one thing (e.g. a fuel slip held in front of an open tank).
            Fill in every part that applies.

            STEP 2 – Documents:
            - Up to 3 documents per photo. Choose the document type from the list below. If none fits, use Other.
            - Read every field you can find. Leave a field out if it is not on the document. Never guess a value.
            - South African formats: money like "R 1 234,50" or "1234.50" → 1234.50. Dates like 27/11/2026 are
              day/month/year. Return dates as yyyy-MM-ddTHH:mm (no time zone) and numbers as plain numbers.
            - Read the items as lines (one line per product or item). One product = one line.
            - Anything readable that fits no field: put it in "extra" as short key/value pairs.
            - Never return full card numbers. Payment method only (cash, card, fuel card, account).

            STEP 3 – Readings:
            - One reading per value shown. Give the value as a number, the unit, the text exactly as shown,
              and your confidence. If part of the display is hidden or blurred, say so in the note.
            - A number written on a document (e.g. ODO on a fuel slip) is a document field, NOT a reading.
            - Warning lights belong in the scene description, not in readings.

            STEP 4 – Scene (always fill in, also for documents and readings, about the surroundings):
            - What is visible, the state of things (tank open, cap off, tyre flat, load covered, damage),
              and any text seen (signs, brand names, station names, registration numbers).

            STEP 5 – Company checks:
            - Answer ONLY the checks below whose "applies to" fits this photo (its document type or the event
              it most likely belongs to). Answer yes, no or unclear. Leave the others out.
            - Answer what the photo actually shows. If you cannot see it clearly, answer unclear.

            STEP 6 – Event hints:
            - Suggest which event type(s) from the list below this photo most likely belongs to, with a
              confidence from 0 to 1. A fuel slip almost always means Refuel; a signed delivery note means
              Offload. Use the place, the time, the driver's hint and the photo together.
            - eventTime: the date and time shown on the item (e.g. slip time), if any.
            - eventPlace: the place shown on the item (station, supplier, customer, site), if any.
            - The driver's hint and caption are only hints. If the photo clearly shows something else,
              go with the photo.

            Flags: add a short flag for anything the office should look at
            (e.g. "registration on slip differs", "totals do not add up", "slip partly unreadable").

            Be accurate rather than complete. An empty field is better than a wrong one.

            DOCUMENT TYPES:
            {{DocTypes}}

            EVENT TYPES:
            {{EventTypes}}

            COMPANY CHECKS:
            {{Checks}}

            CONTEXT (hints only):
            Driver hint: {{DriverHint}}
            Caption: {{Caption}}
            Captured at: {{CapturedAt}}
            Place (from GPS): {{Place}}
            Vehicle: {{Vehicle}}
            """),
        (AiPromptText.NoteText, """
            You read ONE short text note typed by a truck driver in South Africa for a fleet company.
            Drivers write quickly, often with spelling mistakes and short forms. Work out what he means.
            Write all answers in English.

            1. summary: one clear line in plain English saying what the note is about.
            2. eventHints: which event type(s) from the list below the note most likely belongs to,
               with a confidence from 0 to 1. A note can be just a progress report (e.g. "on N1 near
               Polokwane") – then suggest nothing or a low confidence.
            3. eventTime / eventPlace: only if the note mentions them (e.g. "slept at Engen Kranskop").
            4. flags: add "needsOffice" when the driver needs help or the office must act soon
               (breakdown, accident, threat, no money for fuel, load problem, refused delivery).
               Add other short flags if useful.

            The driver's quick pick is only a hint. Go with what the note says.

            EVENT TYPES:
            {{EventTypes}}

            CONTEXT (hints only):
            Driver hint: {{DriverHint}}
            Captured at: {{CapturedAt}}
            Place (from GPS): {{Place}}
            Vehicle: {{Vehicle}}

            NOTE:
            {{Caption}}
            """),
    ];

    private static readonly string[] DocTypes =
    [
        """
        {
          "key": "FuelSlip", "name": "Fuel Slip", "group": "Expenses", "eventHint": "Refuel",
          "useWhen": "Till slip or receipt for diesel or petrol (with or without AdBlue, oil or shop items on it).",
          "place": "Station", "date": "SlipAt",
          "fields": [
            { "name": "Amount", "slot": "Money1", "hint": "Total incl. VAT", "req": true },
            { "name": "PricePerL", "slot": "Money2", "hint": "Price per litre of the fuel" },
            { "name": "Vat", "slot": "Money3", "hint": "VAT amount" },
            { "name": "Litres", "slot": "Num1", "hint": "Litres of diesel or petrol only, NOT AdBlue", "req": true },
            { "name": "OdoOnSlip", "slot": "Num2", "hint": "Odometer written or printed on the slip" },
            { "name": "Station", "slot": "Text1", "hint": "Station name and town", "req": true },
            { "name": "SlipNo", "slot": "Text2", "hint": "Slip, invoice or transaction number" },
            { "name": "Product", "slot": "Text3", "hint": "Diesel, Petrol or Other (no grade)" },
            { "name": "RegOnSlip", "slot": "Text4", "hint": "Vehicle registration on the slip" },
            { "name": "PaymentMethod", "slot": "Text5", "hint": "cash, card, fuel card or account" },
            { "name": "SlipAt", "slot": "Date1", "hint": "Date and time on the slip" }
          ],
          "lines": { "use": true, "categories": ["Diesel", "Petrol", "AdBlue", "Other"] },
          "checks": ["Litres x PricePerL close to the fuel line total", "Line totals add up to Amount"],
          "duplicate": ["SlipNo", "SlipAt", "Amount"]
        }
        """,
        """
        {
          "key": "GeneralReceipt", "name": "General Receipt", "group": "Expenses", "eventHint": null,
          "useWhen": "Any receipt or invoice for something other than fuel: food, parts, repairs, tyres, parking, fines, accommodation, airtime.",
          "place": "Supplier", "date": "ReceiptAt",
          "fields": [
            { "name": "Total", "slot": "Money1", "hint": "Total incl. VAT", "req": true },
            { "name": "Vat", "slot": "Money2", "hint": "VAT amount" },
            { "name": "Supplier", "slot": "Text1", "hint": "Shop or business name and town", "req": true },
            { "name": "ReceiptNo", "slot": "Text2", "hint": "Receipt, invoice or fine number" },
            { "name": "Category", "slot": "Text3", "hint": "One expense category from the list" },
            { "name": "PaymentMethod", "slot": "Text4", "hint": "cash, card, fuel card or account" },
            { "name": "ReceiptAt", "slot": "Date1", "hint": "Date and time on the receipt" },
            { "name": "Description", "slot": "Note1", "hint": "What it was for, if not clear from the lines" }
          ],
          "categories": ["Fuel", "Tyres", "Repairs & parts", "Servicing", "Oil & lubricants", "Wash", "Licences & permits", "Meals", "Accommodation", "Airtime & data", "Tolls", "Parking", "Fines", "Border & customs fees", "Cargo handling", "Other"],
          "lines": { "use": true },
          "checks": ["Line totals add up to Total"],
          "duplicate": [["Supplier", "ReceiptNo", "Total"], ["Supplier", "ReceiptAt", "Total"]]
        }
        """,
        """
        {
          "key": "Pod", "name": "Delivery Note / POD", "group": "Cargo & Logistics", "eventHint": "Offload",
          "useWhen": "Delivery note, waybill or proof of delivery for goods delivered to a customer. Signed or not.",
          "place": "Consignee", "date": "DeliveredAt",
          "fields": [
            { "name": "DocNo", "slot": "Text1", "hint": "Delivery note or waybill number (main reference)", "req": true },
            { "name": "OrderNo", "slot": "Text2", "hint": "Customer order or PO number" },
            { "name": "Consignor", "slot": "Text3", "hint": "Sender" },
            { "name": "Consignee", "slot": "Text4", "hint": "Receiver / customer", "req": true },
            { "name": "Product", "slot": "Text5", "hint": "Main product or commodity" },
            { "name": "ReceivedBy", "slot": "Text6", "hint": "Name of the person who signed" },
            { "name": "RegOnDoc", "slot": "Text7", "hint": "Vehicle registration on the document" },
            { "name": "JobRef", "slot": "Text8", "hint": "Trip or job reference" },
            { "name": "TotalQty", "slot": "Num1", "hint": "Total quantity" },
            { "name": "WeightKg", "slot": "Num2", "hint": "Weight in kg" },
            { "name": "Pallets", "slot": "Num3", "hint": "Number of pallets" },
            { "name": "Address", "slot": "Note1", "hint": "Delivery address" },
            { "name": "Remarks", "slot": "Note2", "hint": "Anything written about shortages, damage or conditions" },
            { "name": "DeliveredAt", "slot": "Date1", "hint": "Date and time on the document" },
            { "name": "TimeIn", "slot": "Date2", "hint": "Arrival time, if shown" },
            { "name": "TimeOut", "slot": "Date3", "hint": "Departure time, if shown" },
            { "name": "Signed", "slot": "Bool1", "hint": "A signature is visible" },
            { "name": "Stamped", "slot": "Bool2", "hint": "A company stamp is visible" },
            { "name": "ExceptionNoted", "slot": "Bool3", "hint": "Damage, shortage or refusal written on it" }
          ],
          "lines": { "use": true },
          "checks": ["Signed false → flag 'delivery note not signed'"],
          "duplicate": ["DocNo", "Consignee"]
        }
        """,
        """
        {
          "key": "CollectionNote", "name": "Collection Note", "group": "Cargo & Logistics", "eventHint": "Load",
          "useWhen": "Collection note, loading slip or waybill for goods collected at the origin (farm, mine, depot, warehouse).",
          "place": "Consignor", "date": "CollectedAt",
          "fields": [
            { "name": "DocNo", "slot": "Text1", "hint": "Collection note or waybill number (main reference)", "req": true },
            { "name": "OrderNo", "slot": "Text2", "hint": "Order or PO number" },
            { "name": "Consignor", "slot": "Text3", "hint": "Collected from" },
            { "name": "Consignee", "slot": "Text4", "hint": "Destination / receiver" },
            { "name": "Product", "slot": "Text5", "hint": "Main product or commodity" },
            { "name": "ReleasedBy", "slot": "Text6", "hint": "Who signed at the origin" },
            { "name": "RegOnDoc", "slot": "Text7", "hint": "Vehicle registration on the document" },
            { "name": "JobRef", "slot": "Text8", "hint": "Trip or job reference" },
            { "name": "TotalQty", "slot": "Num1", "hint": "Total quantity" },
            { "name": "WeightKg", "slot": "Num2", "hint": "Weight in kg" },
            { "name": "Pallets", "slot": "Num3", "hint": "Number of pallets" },
            { "name": "Address", "slot": "Note1", "hint": "Collection address" },
            { "name": "Remarks", "slot": "Note2", "hint": "Anything written about the load or conditions" },
            { "name": "CollectedAt", "slot": "Date1", "hint": "Date and time on the document" },
            { "name": "TimeIn", "slot": "Date2", "hint": "Arrival time, if shown" },
            { "name": "TimeOut", "slot": "Date3", "hint": "Departure time, if shown" },
            { "name": "Signed", "slot": "Bool1", "hint": "A signature is visible" },
            { "name": "Stamped", "slot": "Bool2", "hint": "A company stamp is visible" },
            { "name": "ExceptionNoted", "slot": "Bool3", "hint": "A problem with the load written on it" }
          ],
          "lines": { "use": true },
          "duplicate": ["DocNo", "Consignor"]
        }
        """,
        """
        {
          "key": "WeighbridgeTicket", "name": "Weighbridge Ticket", "group": "Cargo & Logistics", "eventHint": "Weighbridge",
          "useWhen": "Weighbridge or weigh ticket with gross, tare or net mass.",
          "place": "Site", "date": "FirstWeighAt",
          "fields": [
            { "name": "TicketNo", "slot": "Text1", "hint": "Ticket number", "req": true },
            { "name": "Site", "slot": "Text2", "hint": "Weighbridge name and town", "req": true },
            { "name": "RegOnTicket", "slot": "Text3", "hint": "Truck registration on the ticket" },
            { "name": "TrailerRegs", "slot": "Text4", "hint": "Trailer registration(s), as printed" },
            { "name": "Product", "slot": "Text5", "hint": "Product weighed" },
            { "name": "Customer", "slot": "Text6", "hint": "Customer or account" },
            { "name": "DriverOnTicket", "slot": "Text7", "hint": "Driver name on the ticket" },
            { "name": "GrossKg", "slot": "Num1", "hint": "Gross mass in kg", "req": true },
            { "name": "TareKg", "slot": "Num2", "hint": "Tare mass in kg" },
            { "name": "NetKg", "slot": "Num3", "hint": "Net mass in kg" },
            { "name": "OverloadKg", "slot": "Num4", "hint": "Overload in kg, only if shown" },
            { "name": "Fee", "slot": "Money1", "hint": "Weighing fee" },
            { "name": "FirstWeighAt", "slot": "Date1", "hint": "Date and time of the first weighing" },
            { "name": "SecondWeighAt", "slot": "Date2", "hint": "Date and time of the second weighing" },
            { "name": "OverloadNoted", "slot": "Bool1", "hint": "The ticket says overloaded" }
          ],
          "lines": { "use": true, "note": "Axle or axle-group weights when printed: description 'Axle group 1', qty = kg, unit kg" },
          "checks": ["GrossKg - TareKg = NetKg (small tolerance)"],
          "duplicate": ["TicketNo", "Site"]
        }
        """,
        """
        {
          "key": "TollSlip", "name": "Toll Slip", "group": "Cargo & Logistics", "eventHint": "TollGate",
          "useWhen": "Receipt from a toll plaza.",
          "place": "Plaza", "date": "PassedAt",
          "fields": [
            { "name": "Amount", "slot": "Money1", "hint": "Amount paid", "req": true },
            { "name": "Plaza", "slot": "Text1", "hint": "Toll plaza name", "req": true },
            { "name": "Road", "slot": "Text2", "hint": "Route, e.g. N1, N4" },
            { "name": "SlipNo", "slot": "Text3", "hint": "Slip or transaction number" },
            { "name": "VehicleClass", "slot": "Text4", "hint": "Toll class printed on the slip" },
            { "name": "PaymentMethod", "slot": "Text5", "hint": "cash, card or e-tag" },
            { "name": "RegOnSlip", "slot": "Text6", "hint": "Vehicle registration on the slip" },
            { "name": "PassedAt", "slot": "Date1", "hint": "Date and time on the slip", "req": true }
          ],
          "lines": { "use": false },
          "duplicate": ["Plaza", "PassedAt", "Amount"]
        }
        """,
        """
        {
          "key": "Other", "name": "Other document", "group": "General", "eventHint": null,
          "useWhen": "Clearly a document, but none of the types above: licence disc, permit, insurance, certificate, letter, notice.",
          "place": null, "date": "IssueDate",
          "fields": [
            { "name": "Title", "slot": "Text1", "hint": "What it is, in a few words" },
            { "name": "Issuer", "slot": "Text2", "hint": "Who issued it" },
            { "name": "Reference", "slot": "Text3", "hint": "Number on the document" },
            { "name": "Category", "slot": "Text4", "hint": "Legal, Licence, Permit, Insurance or Other" },
            { "name": "RegOnDoc", "slot": "Text5", "hint": "Vehicle registration on the document" },
            { "name": "IssueDate", "slot": "Date1", "hint": "Issue date" },
            { "name": "ExpiryDate", "slot": "Date2", "hint": "Expiry date (important for discs and permits)" },
            { "name": "Amount", "slot": "Money1", "hint": "Amount, only if there is one" },
            { "name": "Summary", "slot": "Note1", "hint": "One or two lines in plain words" },
            { "name": "SearchText", "slot": "Note2", "hint": "All readable text, for searching" }
          ],
          "lines": { "use": false }
        }
        """,
    ];
}
