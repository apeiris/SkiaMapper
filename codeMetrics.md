string helpText =
    $"Load an existing X12 payload (.TXT, .EDI) to automatically infer and populate the appropriate destination schema before wiring fields from the source document.\r\n\r\n" +
    $"• Loaded files are retained in: {WorkspaceStateFilePath}\r\n" +
    "• Right-click any element or attribute to assign a constant value or clear a mapping.\r\n" +
    "• Mapped nodes highlight in green, constant values show an amber badge, and unmapped fields remain grey.";# Code Metrics

Tracks codebase size across iterations.

> **Tracked Text/Source Extensions:** `.cs`, `.xml`, `.csproj`, `.md`, `.json`, `.xslt`, `.config`
<table>
  <thead>
    <tr>
      <th align="left">Date</th>
      <th align="left">Commit#</th>
      <th align="left">Commit Message</th>
      <th align="right">C# <br> Files (<code>.cs</code>)</th>
      <th align="right">C# Lines</th>
      <th align="right">All Tracked Text/Source Lines</th>
      <th align="right">Total Tracked Files</th>
      <th align="right">Total Tracked Size on Disk</th>
    </tr>
  </thead>
  <tbody>
    <tr>
      <td align="left">2026-12-07</td>
      <td align="left"><code>f188a40</code></td>
      <td align="left">feat: add destination node context menu for setting constant values</td>
      <td align="right">26</td>
      <td align="right">7,894</td>
      <td align="right">10,224</td>
      <td align="right">63</td>
      <td align="right">54,851.5 KB (~53.6 MB)</td>
    </tr>
    <tr>
      <td align="left">2026-12-08</td>
      <td align="left"><code>4dcc587</code></td>
      <td align="left">feat: store destination constants directly on XML nodes with visual indicator</td>
      <td align="right">26</td>
      <td align="right">8,023</td>
      <td align="right">10,353</td>
      <td align="right">63</td>
      <td align="right">54,858.8 KB (~53.6 MB)</td>
    </tr>
    <tr>
      <td align="left">2026-12-08</td>
      <td align="left"><code>01d4e7b</code></td>
      <td align="left">fix: rebuild destination node Y-cache on schema load so startup wires render</td>
      <td align="right">26</td>
      <td align="right">8,056</td>
      <td align="right">10,397</td>
      <td align="right">64</td>
      <td align="right">54,860.7 KB (~53.6 MB)</td>
    </tr>
    <tr>
      <td align="left">2026-12-08</td>
      <td align="left"><code>97822c9</code></td>
      <td align="left">feat: add Promote to Table context menu action for PDF marked fields</td>
      <td align="right">26</td>
      <td align="right">8,093</td>
      <td align="right">10,435</td>
      <td align="right">64</td>
      <td align="right">54,862.8 KB (~53.6 MB)</td>
    </tr>
    <tr>
      <td align="left">2026-12-08</td>
      <td align="left"><code>39492fa</code></td>
      <td align="left">feat: host functoid toolbox in always-on-top overlay control</td>
      <td align="right">26</td>
      <td align="right">8,178</td>
      <td align="right">10,521</td>
      <td align="right">64</td>
      <td align="right">54,866.5 KB (~53.6 MB)</td>
    </tr>
    <tr>
      <td align="left">2026-12-08</td>
      <td align="left"><code>c231f56</code></td>
      <td align="left">feat: enable dragging scrollbar handles across source, destination, and toolbox panels</td>
      <td align="right">26</td>
      <td align="right">8,232</td>
      <td align="right">10,633</td>
      <td align="right">64</td>
      <td align="right">54,870.7 KB (~53.6 MB)</td>
    </tr>
    <tr>
      <td align="left">2026-12-08</td>
      <td align="left"><code>f648bd5</code></td>
      <td align="left">refactor: remove dead destination panel code and deduplicate scrollbar drag logic</td>
      <td align="right">26</td>
      <td align="right">8,102</td>
      <td align="right">10,513</td>
      <td align="right">64</td>
      <td align="right">54,863.0 KB (~53.6 MB)</td>
    </tr>
    <tr>
      <td align="left">2026-12-09</td>
      <td align="left"><code>e033d67</code></td>
      <td align="left">feat: add panel Find(text) search, preserve destination XSLT hierarchy, and update functoids</td>
      <td align="right">27</td>
      <td align="right">8,603</td>
      <td align="right">11,110</td>
      <td align="right">65</td>
      <td align="right">54,885.0 KB (~53.6 MB)</td>
    </tr>
    <tr>
      <td align="left">2026-12-10</td>
      <td align="left"><code>d99b676</code></td>
      <td align="left">feat: highlight connected nodes, track destination dirty state, preserve X12 ISA hierarchy and whitespace constants, and add raw output view</td>
      <td align="right">27</td>
      <td align="right">8,906</td>
      <td align="right">11,423</td>
      <td align="right">65</td>
      <td align="right">54,900.2 KB (~53.6 MB)</td>
    </tr>
    <tr>
      <td align="left">2026-12-12</td>
      <td align="left"><code>c5ddd4a</code></td>
      <td align="left">feat: add constant length indicator, panel help popups, full-name XSLT export, and X12NetCore EDI inference</td>
      <td align="right">28</td>
      <td align="right">8,961</td>
      <td align="right">11,493</td>
      <td align="right">66</td>
      <td align="right">54,903.0 KB (~53.6 MB)</td>
    </tr>
    <tr>
      <td align="left">2026-12-12</td>
      <td align="left"><code>3b71d5c</code></td>
      <td align="left">refactor: deduplicate schema tree hit-testing and remove unreachable log</td>
      <td align="right">28</td>
      <td align="right">8,915</td>
      <td align="right">11,457</td>
      <td align="right">66</td>
      <td align="right">54,901.5 KB (~53.6 MB)</td>
    </tr>
    <tr>
      <td align="left">2026-12-17</td>
      <td align="left"><code>a4b8cd7</code></td>
      <td align="left">feat: preserve mappings on destination edit, highlight PDF wire sources, and keep functoid method names</td>
      <td align="right">28</td>
      <td align="right">7,769</td>
      <td align="right">9,987</td>
      <td align="right">46</td>
      <td align="right">506.4 KB (~0.5 MB)</td>
    </tr>
    <tr>
      <td align="left">2026-12-20</td>
      <td align="left"><code>765a04d</code></td>
      <td align="left">fix: restore SkiaSharp 4.159.0 and Microsoft.Data.SqlClient 8.0.0</td>
      <td align="right">31</td>
      <td align="right">8,657</td>
      <td align="right">10,952</td>
      <td align="right">50</td>
      <td align="right">554.6 KB (~0.5 MB)</td>
    </tr>
    <tr>
      <td align="left">2026-12-29</td>
      <td align="left"><code>3c1707e</code></td>
      <td align="left">feat: add nested group boxes, wire conduit boxes, custom group colors, and LogEmit</td>
      <td align="right">31</td>
      <td align="right">11,632</td>
      <td align="right">14,364</td>
      <td align="right">51</td>
      <td align="right">647.9 KB (~0.6 MB)</td>
    </tr>
  </tbody>
</table>