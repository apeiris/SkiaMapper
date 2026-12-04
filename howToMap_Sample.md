# Mapping `InstitutionalClaim5010.txt.pdf` to `X223-837-institutional-claim.xml` in SkiaMapper

## 1. Load the Source PDF & Destination Schema
1. **Source Document (Left Panel):** Click the **`...`** button in the header and select `C:\EDI\TestCases\InstitutionalClaim5010.txt.pdf`.
2. **Destination Document (Right Panel):** Click the **`...`** button in the header and select `C:\ASC X12\005010\Technical Reports\Type 3\Finals\Examples\005010X223 Health Care Claim Institutional\X223-837-institutional-claim.xml`.
   - The right panel header will display `Destination Document: X223-837-institutional-claim.xml`.

## 2. Navigate & Zoom the PDF (Optional)
- **Switch Pages:** Use the **`<`** and **`>`** buttons in the left footer bar.
- **Zoom:** Scroll with the **Mouse Wheel** or click **`-` / `+`** in the footer (`100%`–`400%`). Click the **`%`** button to reset to `100%`.
- **Pan:** **Middle-Mouse drag** (or scroll vertically when zoomed in).

## 3. Mark Single PDF Input Fields
1. **Click and drag** a rectangle over any single-value box on the PDF (e.g., Patient Name, Claim ID, Total Charges, `ISA01`).
2. **Right-click** the marked rectangle and select **Rename Input Field...** to give it a descriptive name.
   - **Tip:** Click a field's label pill to toggle its alignment between left and right if it overlaps nearby fields.
   - **Tip:** Right-click and choose **Copy Extracted Text** to verify the text extracted from that region.

## 4. Mark Repeating Service Lines (Loop + Child Fields)
For repeating rows (such as institutional claim service lines):
1. **Mark the outer table area:** Click and drag a rectangle covering all rows of the repeating table.
2. **Enable loop mode:** Right-click the outer rectangle and select **Toggle Repeating Loop (Iterations)** (it will display a purple dashed border and `[Loop]`).
3. **Mark child column fields inside the loop:**
   - Right-click the loop box and select **Add Child Field Inside** (or click and drag inside the loop box away from its right-edge port circle, or hold `Alt` while dragging).
   - Draw a rectangle for each column (e.g., `RevCode`, `HCPCS`, `ServiceDate`, `Units`, `LineCharge`) across a row and rename each child field.
   - SkiaMapper automatically groups the parent box into `<Row Index="1">`, `<Row Index="2">`, etc., and slices each row by the child column spans.

## 5. Map Fields to `X223-837-institutional-claim.xml`
1. In the **Destination Document** tree (right), expand the target hierarchy (e.g., `Interchange` -> `FunctionGroup` -> `Transaction` -> `Loop [1000A]`, `Loop [2300]`, `Loop [2400]`).
2. **Direct Mapping:** Drag from a PDF field's **right-edge port circle** across the center canvas and drop it onto the target XML element or attribute in the right panel.
   - For child fields inside a `[Loop]`, drop them onto the elements inside the corresponding destination `Loop [...]` (e.g., `Loop [2400]/SV2/SV202`). `XsltMapGenerator` automatically wraps that `Loop` in `<xsl:for-each>` over the PDF rows.
3. **With Functoids (Optional):** Drag a functoid from the **Functoid Toolbox** onto the center canvas, connect the PDF field port to the functoid's input port, and connect the functoid's output port to the destination XML node.

## 6. Execute & Verify Output
1. In the **Functoid Toolbox**, check **Show Output** if you want to preview the transformed XML immediately, then click **Execute**.
2. SkiaMapper will:
   - Extract all marked PDF fields and loop rows into XML.
   - Generate `CanvasMapExport.xslt` (showing the active `.xslt` name in the `MainForm` title bar).
   - Execute the transformation, write `POoutput.xml`, and open it in the non-modal **Transformed output** viewer.
3. Click **Save** in the toolbox to save the `.xslt` mapping project (your active workspace, splitter widths, and PDF zoom/pan state are also saved automatically when closing the app).


## 7. Example: Mapping Box 1 (Billing Provider) to `Loop [2010AA]`
On a UB-04 Institutional Claim (`InstitutionalClaim5010.txt.pdf`), **Box 1** (top-left) contains the **Billing Provider Name, Street Address, and City / State / ZIP**.

In `X223-837-institutional-claim.xml`, these fields map under:
`Interchange` -> `FunctionGroup` -> `Transaction` -> `HierarchicalLoop [2000A]` -> `Loop [2010AA]`

### Option A: Mark Separate Boxes in Box 1 (No Functoids Needed)
1. Zoom into **Box 1** on Page 1 using the mouse wheel or `+` button.
2. Draw separate rectangles over each part and rename them:
   - `Box1_Name` -> drag port to **`Loop [2010AA] / NM1 / NM103`**
   - `Box1_Address` -> drag port to **`Loop [2010AA] / N3 / N301`**
   - `Box1_City` -> drag port to **`Loop [2010AA] / N4 / N401`**
   - `Box1_State` -> drag port to **`Loop [2010AA] / N4 / N402`**
   - `Box1_Zip` -> drag port to **`Loop [2010AA] / N4 / N403`**
3. *(Optional)* Drop a **Trim** functoid between any field and its destination to remove extra whitespace.

### Option B: Mark All of Box 1 Once + Use Functoids to Parse Lines
1. Draw one rectangle covering all of **Box 1** and rename it **`Box1_BillingProvider`**.
2. Drag **5** copies of **Trim** (from the **String** category in the Functoid Toolbox) onto the center canvas, and connect **`Box1_BillingProvider`** to the input port of each one.
3. **Right-click each functoid -> Edit Script Block...** (`EditorDialog`), replace the script body with the corresponding C# snippet, and click **Save & Apply**:

   - **To `Loop [2010AA] / NM1 / NM103` (Provider Name — Line 1):**
     ```csharp
     public string GetBox1Name(string box1) {
         var lines = (box1 ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
         return lines.Length > 0 ? lines[0].Trim() : string.Empty;
     }
     ```
   - **To `Loop [2010AA] / N3 / N301` (Address — Line 2):**
     ```csharp
     public string GetBox1Address(string box1) {
         var lines = (box1 ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
         return lines.Length > 1 ? lines[1].Trim() : string.Empty;
     }
     ```
   - **To `Loop [2010AA] / N4 / N401` (City — Line 3):**
     ```csharp
     public string GetBox1City(string box1) {
         var lines = (box1 ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
         if (lines.Length < 3) return string.Empty;
         var m = System.Text.RegularExpressions.Regex.Match(lines[2].Trim(), @"^(.+?)[,\s]+([A-Za-z]{2})\s+(\d{5}(?:-\d{4})?)");
         return m.Success ? m.Groups[1].Value.Trim() : string.Empty;
     }
     ```
   - **To `Loop [2010AA] / N4 / N402` (State — Line 3):**
     ```csharp
     public string GetBox1State(string box1) {
         var lines = (box1 ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
         if (lines.Length < 3) return string.Empty;
         var m = System.Text.RegularExpressions.Regex.Match(lines[2].Trim(), @"^(.+?)[,\s]+([A-Za-z]{2})\s+(\d{5}(?:-\d{4})?)");
         return m.Success ? m.Groups[2].Value.Trim() : string.Empty;
     }
     ```
   - **To `Loop [2010AA] / N4 / N403` (ZIP — Line 3):**
     ```csharp
     public string GetBox1Zip(string box1) {
         var lines = (box1 ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
         if (lines.Length < 3) return string.Empty;
         var m = System.Text.RegularExpressions.Regex.Match(lines[2].Trim(), @"^(.+?)[,\s]+([A-Za-z]{2})\s+(\d{5}(?:-\d{4})?)");
         return m.Success ? m.Groups[3].Value.Trim() : string.Empty;
     }
     ```

4. Click **Execute** in the Functoid Toolbox to verify the generated `<Loop LoopId="2010AA">` output in `POoutput.xml`.


## 8. Example: Mapping Box 31 (Occurrence Code & Date) to `Loop [2300] / HI`
On a UB-04 Institutional Claim (`InstitutionalClaim5010.txt.pdf`), **Box 31** (**Occurrence Code & Date**, rows `31a` and `31b`) maps under **`Loop [2300]` -> `HI` (Occurrence Information)** in `X223-837-institutional-claim.xml`.

### 1. Mark Box 31 Fields on the PDF
Zoom into **Box 31** and draw rectangles for:
- `Box31a_Code` (the 2-character occurrence code on line `a`)
- `Box31a_Date` (the date on line `a`)
- `Box31b_Code` (if present on line `b`)
- `Box31b_Date` (if present on line `b`)

*(If `Box31a` is marked as a single box containing `"A1 11/11/1926"`, use **String Split** with delimiter `" "` and index `0` for Code, `1` for Date.)*

### 2. Map Box 31a -> `Loop [2300] / HI / HI01`
1. **Qualifier `HI0101` (`"BH"`):**
   - Drag a **String Constant** functoid onto the canvas, right-click -> **Edit Script Block...**, set `return "BH";`, and wire it to **`HI01 / HI0101`**.
2. **Occurrence Code `HI0102`:**
   - Wire `Box31a_Code` (optionally through **Trim**) to **`HI01 / HI0102`**.
3. **Date Format Qualifier `HI0103` (`"D8"`):**
   - Drag a **String Constant** functoid, set `return "D8";`, and wire it to **`HI01 / HI0103`**.
4. **Occurrence Date `HI0104` (`yyyyMMdd`):**
   - Drag a **Trim** (or **String**) functoid onto the canvas, wire `Box31a_Date` to its input, and wire its output to **`HI01 / HI0104`**.
   - Right-click the functoid -> **Edit Script Block...** and convert the PDF date to `yyyyMMdd`:
     ```csharp
     public string FormatX12Date(string rawDate) {
         if (string.IsNullOrWhiteSpace(rawDate)) return string.Empty;
         string s = rawDate.Trim();
         if (DateTime.TryParse(s, out var dt)) return dt.ToString("yyyyMMdd");
         if (DateTime.TryParseExact(s, new[] { "MMddyy", "MMddyyyy", "MM-dd-yy", "MM-dd-yyyy", "MM/dd/yy", "MM/dd/yyyy" },
             System.Globalization.CultureInfo.InvariantCulture,
             System.Globalization.DateTimeStyles.None, out dt)) {
             return dt.ToString("yyyyMMdd");
         }
         return s;
     }
     ```

### 3. Map Box 31b -> `Loop [2300] / HI / HI02` (If Present)
Repeat the same wiring for line `b`:
- `"BH"` -> **`HI02 / HI0201`**
- `Box31b_Code` -> **`HI02 / HI0202`**
- `"D8"` -> **`HI02 / HI0203`**
- `Box31b_Date` -> `FormatX12Date` -> **`HI02 / HI0204`**

Click **Execute** to verify the generated `<HI>` segment in `POoutput.xml`.
