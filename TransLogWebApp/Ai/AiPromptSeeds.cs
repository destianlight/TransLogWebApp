using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Ai;

/// <summary>
/// The starting prompts (the router media.classify, the extractors media.extract.document / .reading / .scene,
/// note.text and, part 8b, event.match) and the 7 first-release document types, added at start-up only when missing (by key). A change made by a
/// system admin is never undone. The old single prompt media.photo is switched off ONCE, when the router is first added.
/// </summary>
public static class AiPromptSeeds
{
    /// <summary>Prompts that the router and extractors replace.</summary>
    private static readonly string[] RetiredKeys = ["media.photo"];

    public static async Task RunAsync(AppDbContext db, ILogger logger)
    {
        var now = DateTime.UtcNow;

        // First run of this version: the router does not exist yet, so the old prompts are switched off (never deleted:
        // AI calls already logged point at them).
        if (!await db.AiPrompts.AnyAsync(p => p.Key == AiPromptText.MediaClassify))
        {
            foreach (var old in await db.AiPrompts.Where(p => RetiredKeys.Contains(p.Key) && p.IsActive).ToListAsync())
                old.IsActive = false;
        }

        // Part 8b1: TransLog's own starting versions that were improved later. Replaced only while the active version is
        // still TransLog's own (never one a system admin wrote), once.
        foreach (var (key, fromVersion, note) in Upgrades)
        {
            var active = await db.AiPrompts.FirstOrDefaultAsync(p => p.Key == key && p.IsActive);
            if (active is null || active.Version != fromVersion || active.CreatedById is not null)
                continue;
            if (await db.AiPrompts.AnyAsync(p => p.Key == key && p.Version > fromVersion))
                continue;
            var text = Prompts.First(p => p.Key == key).Text;
            active.IsActive = false;
            await db.SaveChangesAsync(); // first, so two versions are never active at once
            db.AiPrompts.Add(new AiPrompt
            {
                Key = key,
                Version = fromVersion + 1,
                Text = text.Trim(),
                Think = active.Think,
                IsActive = true,
                Note = note,
                CreatedAt = now,
            });
            await db.SaveChangesAsync();
        }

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

        // Part 8b: the AI matching settings, shown under "Other settings" so a system admin can change them.
        foreach (var (key, value, description) in new[]
                 {
                     (SettingKeys.MatchMinConfidence, "0.7", SettingKeys.MatchMinConfidenceDescription),
                     (SettingKeys.WeakHintConfidence, "0.5", SettingKeys.WeakHintConfidenceDescription),
                     // Part 12a: the heat map (Places).
                     (SettingKeys.PoiMinSamples, "5", SettingKeys.PoiMinSamplesDescription),
                     (SettingKeys.PoiStrongShare, "0.8", SettingKeys.PoiStrongShareDescription),
                     // Part 13a: the fuel report.
                     (SettingKeys.FuelNormalIntervals, "10", SettingKeys.FuelNormalIntervalsDescription),
                     (SettingKeys.FuelNormalBandPercent, "25", SettingKeys.FuelNormalBandPercentDescription),
                     (SettingKeys.FuelMinIntervals, "3", SettingKeys.FuelMinIntervalsDescription),
                     (SettingKeys.FuelOdoMatchPercent, "1", SettingKeys.FuelOdoMatchPercentDescription),
                 })
        {
            if (await db.SystemSettings.AnyAsync(s => s.Key == key))
                continue;
            db.SystemSettings.Add(new SystemSetting
            {
                Key = key,
                Value = value,
                HasOwnScreen = false,
                Description = description,
                UpdatedAt = now,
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

    /// <summary>Part 8b1: prompts whose starting version TransLog improved: key, the version replaced, the note on the new one.</summary>
    private static readonly (string Key, int FromVersion, string Note)[] Upgrades =
    [
        (AiPromptText.EventMatch, 1, "TransLog 8b1: clearer confidence rules (a clear slip with no matching event is a confident \"new\")"),
    ];

    private static readonly (string Key, string Text)[] Prompts =
    [
        (AiPromptText.MediaClassify, """
            You are classifying ONE photo sent by a truck driver in South Africa. Look at the photo and answer with one json object only.

            If the photo shows a printed document (slip, receipt, ticket, note, disc, permit, letter), set kind to "document"
            and set docType to the key of the best match from this list (use the key exactly):
            {{DocTypeList}}

            If the photo shows a number on a display or gauge (odometer, trip meter, fuel gauge, hubometer, engine hours),
            set kind to "reading".

            If the photo shows anything else (truck, trailer, tank, load, damage, road, queue, workshop, accident,
            border post), set kind to "scene".

            If you cannot tell, set kind to "other".

            Rules:
            - If a document is held in front of something else (for example a fuel slip over an open tank), classify by the DOCUMENT.
            - If it is clearly a document but none of the types fits, use the type for other documents if the list has one.
              Do not force a type.
            - confidence is a number from 0 to 1.
            - No explanation. One json object only.
            """),
        (AiPromptText.MediaDocument, """
            You are analysing ONE photo from a South African truck driver for a fleet office.
            The driver only takes photos and drives; he explains nothing. Write all summaries and descriptions in English.

            A router has already looked at the photo and said:
            {{Router}}

            {{DocType}}

            Do these in order:
            1. Extract the fields of this document type.
            2. Extract the lines, if the type uses lines (one line per product or item).
            3. Describe the scene around the document (for example: is it held over an open tank or filler neck?).
            4. Answer the company checks below.
            5. Event hints: which event type from the list below fits, with a confidence from 0 to 1. Use, in this order:
               (a) the photo and the scene, (b) the extracted fields, (c) the place from GPS, (d) the driver's hint.
               Never use the driver's hint alone if the photo contradicts it.
            6. eventTime and eventPlace: from the document, as the document type says above.
            7. flags: a short note for anything the office should look at
               (for example "registration on slip differs", "totals do not add up", "slip partly unreadable").

            Rules:
            - Accuracy over completeness. An empty field is better than a wrong one. Never guess a value.
            - South African formats: money like "R 1 234,50" or "1234.50" becomes 1234.50. Dates like 27/11/2026 are
              day/month/year. Return dates as yyyy-MM-ddTHH:mm (no time zone) and numbers as plain numbers.
            - Never return full card numbers. Payment method only (cash, card, fuel card, account).
            - Anything readable that fits no field goes in "extra" as short key/value pairs.
            - Calculate a value only if the rules of the document type above allow it, and then add a flag.

            EVENT TYPES:
            {{EventTypes}}

            COMPANY CHECKS (answer yes, no or unclear; leave out a check that does not apply to this photo):
            {{Checks}}

            CONTEXT (hints only; the photo wins if it disagrees):
            Driver hint: {{DriverHint}}
            Caption: {{Caption}}
            Captured at: {{CapturedAt}}
            Place (from GPS): {{Place}}
            Vehicle: {{Vehicle}}
            """),
        (AiPromptText.MediaReading, """
            You are analysing ONE photo of a gauge or display from a South African truck driver for a fleet office.
            The driver only takes photos and drives; he explains nothing. Write all summaries and descriptions in English.

            A router has already looked at the photo and said:
            {{Router}}

            Do these in order:
            1. readings: one reading per value shown. Give type (odometer, trip, engineHours, hubometer or fuelGauge),
               the value as a number, the unit, the text exactly as shown, and your confidence. If part of the display is
               hidden or blurred, say so in the note.
            2. Describe the scene around the display: warning lights, dashboard, anything that stands out.
               Warning lights belong in the scene state, not in readings.
            3. Answer the company checks below.
            4. Event hints: which event type from the list below fits, with a confidence from 0 to 1. A reading alone
               often says little: use a low confidence, or suggest nothing, when the photo does not show more.
            5. flags: a short note for anything the office should look at.

            Rules:
            - Accuracy over completeness. Never guess a digit you cannot see.
            - Leave eventTime and eventPlace out unless the photo shows them.

            EVENT TYPES:
            {{EventTypes}}

            COMPANY CHECKS (answer yes, no or unclear; leave out a check that does not apply to this photo):
            {{Checks}}

            CONTEXT (hints only; the photo wins if it disagrees):
            Driver hint: {{DriverHint}}
            Caption: {{Caption}}
            Captured at: {{CapturedAt}}
            Place (from GPS): {{Place}}
            Vehicle: {{Vehicle}}
            """),
        (AiPromptText.MediaScene, """
            You are analysing ONE photo from a South African truck driver for a fleet office.
            The driver only takes photos and drives; he explains nothing. Write all summaries and descriptions in English.

            A router has already looked at the photo and said:
            {{Router}}

            Do these in order:
            1. Describe the scene: what is visible (truck, trailer, tank, load, people, buildings), the state of things
               (tank open, cap off, tyre flat, load covered, damage, queue, smoke) and any text seen (signs, brand names,
               station names, registration numbers).
            2. Answer the company checks below.
            3. Event hints: which event type from the list below fits, with a confidence from 0 to 1. Use, in this order:
               (a) the photo and the scene, (b) the place from GPS, (c) the driver's hint.
               Never use the driver's hint alone if the photo contradicts it. A truck on a road with nothing else to
               see is Unknown or Stop with a low confidence.
            4. flags: a short note for anything the office should look at.

            Rules:
            - Accuracy over completeness. Describe what you see, do not guess what you cannot see.
            - Leave eventTime and eventPlace out unless the photo shows them (for example a sign with the place name).

            EVENT TYPES:
            {{EventTypes}}

            COMPANY CHECKS (answer yes, no or unclear; leave out a check that does not apply to this photo):
            {{Checks}}

            CONTEXT (hints only; the photo wins if it disagrees):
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
        (AiPromptText.EventMatch, """
            You help build the event timeline of ONE truck in a South African fleet. An event is something the truck or
            driver did at one place over a time: Refuel, Load, Offload, Sleep, Weighbridge and so on. Every photo the
            driver takes is put into one event.

            The timeline's simple rules could not place the item below, for this reason:
            {{Why}}

            Decide where the item belongs:
            - "attach": it belongs to one of the candidate events below. Give its eventId exactly as listed.
            - "new": it is a different event that is not in the list. Give the eventType code from the event types list.
            - "unsure": you cannot tell with reasonable confidence. The office will decide. This is a good answer when the
              facts are thin; never guess just to give an answer.

            How to decide:
            1. The item's own time and place (printed on a slip) count more than when the photo was taken. Drivers often
               photograph slips hours later, so a slip photographed today may belong to an event yesterday.
            2. Match on the kind of activity: a fuel slip belongs with a Refuel, a weighbridge ticket with a Weighbridge,
               a delivery note with an Offload, a collection note with a Load.
            3. Match on place: the same station, town, depot or customer name, or a short distance.
            4. Match on time: the item's own time inside or close to the event's time.
            5. A Stop or Unknown event at the same place and time is a good match for a typed item; then also give the
               eventType the item shows (the event becomes that type).
            6. Two slips of the same kind at different places or times are two different events.
            7. If nothing in the list fits but the item clearly shows an activity, answer "new" with that eventType.

            eventType: for "new", always give it. For "attach", give it only when the event is Stop or Unknown and the item
            shows what it really was; otherwise leave it out.
            confidence: from 0 to 1, how sure you are of the decision. Be decisive when the facts are clear:
            - 0.85 or more for "new" when the item clearly shows its activity and its own time or place, and no candidate
              is at that place and time. Few or unrelated candidates are NOT a reason for a low confidence: they are the
              reason the answer is "new".
            - 0.85 or more for "attach" when the activity, place and time all match one candidate.
            - Below 0.6 only when the item itself is unclear (type, time or place cannot be read), or two candidates
              fit equally well; then "unsure" is usually the better answer.
            reason: one short line in plain English for the fleet office, for example
            "Engen Harrismith slip at 14:05 matches the Refuel at Harrismith 13:58 to 14:20".

            EVENT TYPES:
            {{EventTypes}}

            VEHICLE: {{Vehicle}}

            THE ITEM:
            {{Item}}

            CANDIDATE EVENTS (oldest first; times are South African time):
            {{Candidates}}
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
          "lines": { "use": true, "categories": "expense" },
          "rules": [
            "Product is Diesel, Petrol or Other. No grade and no 10ppm.",
            "Litres is diesel or petrol only, never AdBlue. AdBlue and shop items are their own lines (category AdBlue, Oil & lubricants or the closest one from the list, AdBlue qty in L).",
            "If the slip lists only one fuel line, return one line.",
            "PricePerL may be calculated as Amount divided by Litres ONLY if it is not printed; then add the flag 'PricePerL calculated, not printed'.",
            "Vat may be calculated as Amount minus (Amount divided by 1.15) ONLY if it is not printed; then add the flag 'VAT calculated, not printed'.",
            "Never calculate Litres, Amount, OdoOnSlip or SlipNo.",
            "If the slip is held over an open tank or filler neck, say so in the scene state."
          ],
          "expense": { "amount": "Amount", "categoryField": "Product" },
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
          "categories": "expense",
          "lines": { "use": true, "categories": "expense" },
          "expense": { "amount": "Total", "categoryField": "Category" },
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
          "expense": { "amount": "Fee", "category": "Weighbridge fees", "lines": false },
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
          "expense": { "amount": "Amount", "category": "Tolls" },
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
