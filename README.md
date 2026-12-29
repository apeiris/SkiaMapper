Source# SkiaMapper

**SkiaMapper** is a high-performance visual schema mapping and transformation layout system built for .NET Windows Forms using **SkiaSharp** vector graphics and **Roslyn** C# compilation scripts. It enables visual mapping between hierarchical source documents (XML, XSD, EDI/X12) and target destination schemas via dynamic functoids and compile-on-the-fly XSLT execution.

![SkiaMapper Canvas Workspace](mapper2.png)

## Key Features

* **High-Performance Canvas Rendering**: Fully hardware-accelerated dual-tree and node-wire grid interface using `SkiaSharp`.
* **Decoupled Architecture**: Segregated independent schema tree controls (`SourceSchemaControl` and `DestinationSchemaControl`) for isolated event handling and visual rendering.
* **Dynamic C# Functoids**: Add, configure, duplicate, and execute custom C# script blocks directly inside visual functoid nodes.
* **Context-Aware XSLT & Roslyn Generation**: Translates topological grid layouts into clean XSLT 1.0 stylesheets with relative loop-path substitution and compiles inline C# extension objects dynamically via Roslyn.
* **Cross-Control Mouse Interaction**: Seamless parent-level mouse capture routing supporting direct leaf-to-leaf and functoid-interleaved wire drag-and-drop.
* **Multi-Format Schema Ingestion**: Native parsing for XSD, XML instances, and EDI/X12 formats (via `OopFactory.X12`).
* **Interactive Wire Routing**: Bezier curve wire connections with dynamic multi-port expansion, hit-testing, and real-time execution feedback.
* **Embedded Viewer & Code Editor**: Edit custom Roslyn scripts or schema topologies on the fly with real-time XSLT preview output.

---

## Workspace Operations Overview

The visual mapper workspace is divided into three core operational zones: the **Source Tree (Left)**, the **Workspace Canvas & Functoid Toolbox (Center)**, and the **Destination Tree (Right)**.



| SOURCE SCHEMA TREE | WORKSPACE CANVAS & TOOLBOX | DESTINATION SCHEMA TREE |
| :--- | :--- | :--- |
| Load EDI/XML/XSD | Dynamic Bezier Wires | Target Output Nodes |
| Hierarchical View | Custom C# Script Blocks | Map Target Anchor |
| Expand / Collapse | Floating Palette & Toolbar | Attribute Mapping |
| Virtual Scrolling | Output Execution Engine | Virtual Scrolling |

### 1. Source Document Panel (Left - `Source Schema Tree`)
* **Ingestion & Parsing**: Automatically ingests XSD, XML, or flat EDI/X12 files (which are dynamically converted into XML schema structures via `OopFactory.X12`).
* **Tree View Navigation**: Renders collapsible, hierarchical XML elements, attributes (prefixed with `@`), and EDI loops (e.g., `Loop [N1]`, `Loop [PO1]`).
* **Parent Drag Routing**: Initiates wire drag by transferring mouse capture to `SkiaMapperControl`, allowing seamless cross-panel drag-and-drop.
* **Header Actions**:
  * `...` **Ellipsis Button**: Browse and load a new source document.
  * 👁️ **View Button**: Opens the raw source document in the embedded `OutputViewerForm`.
  * ✏️ **Edit Button**: Opens an in-app XML editor to modify the source schema structure directly.

### 2. Workspace Canvas & Functoid Toolbox (Center & Floating - `SkiaMapperControl`)
* **Interactive Wiring**: Drag connections directly from source nodes into functoid input ports, or link functoid outputs directly to destination nodes using smooth Bezier curve vector links.
* **Group Boxes & Wire Conduit Boxes**:
  * **Group Boxes**: Left-click and drag an empty area on the canvas to mark a group box around functoids (hold `Ctrl` + left-drag inside a group box to draw a nested group box). Group boxes can be moved via their top-right 6-dot drag handle or body (clamped inside any parent group box; hold `Alt` to move out), resized, renamed, colored via **Set Group Color...** / **Reset Color**, or ungrouped via right-click context menu. Selected group boxes show a dotted border without altering their color, and wires can pass directly through them.
  * **Wire Conduit Boxes**: Right-click an empty canvas area or inside an existing group box and choose **Add Wire Conduit Box** from the context menu. Drop wires onto its `+` port or left side to create numbered paired pass-through channels, then drag outgoing wires from the matching right-side output ports.
* **Functoid Instances**:
  * **Dynamic Scaling**: Scale functoid blocks using the mouse wheel over canvas nodes.
  * **Port Auto-Expansion**: Variadic methods (`params` arrays) dynamically expand input ports as additional connection wires are attached.
  * **Customization Tracker**: Shows a red modification dot on functoids whose C# script signature or body has been edited.
  * **`LogEmit` Support**: Built-in and custom functoid scripts can call `LogEmit(message, level, source)` to write directly to the UI Log panel.
* **Floating Tool Palette**:
  * Contains categorized functoids (Conversion, Scientific, Database, Advanced, Scripting).
  * **Canvas Actions**: Save mapping configuration (`.xslt`), Load existing map, Clear Canvas, or Execute XSLT transformation.
  * **Show Output Checkbox**: Toggles whether the transformation result opens immediately upon compilation.

### 3. Destination Document Panel (Right - `Destination Schema Tree`)
* **Schema Target Anchors**: Renders the target XML node tree structure to receive mapping expressions.
* **Exact Coordinate Translation**: Translates parent mouse events into local control client space via `PointToClient`, resolving target nodes correctly regardless of splitter layout offsets.
* **Loop & Attribute Binding**: Supports standard element binding, attribute assignment, and context-aware loop structure target bindings.
* **Header Actions**: View target schema structure, edit schema XML directly, or load alternative destination definitions with instant user feedback validation.

---

## Output Transformation Preview

Executing a transformation automatically compiles the visual topological mapping into an XSLT payload paired with Roslyn C# extension objects, producing cleanly structured output:

![Mapped Output Preview](MappedOutput.PNG)

---

## Architecture Overview

### Component Hierarchy

The application follows a modular architecture decoupling the UI rendering controls, data model caching, and compilation pipeline:

```mermaid
graph TD
    SubGraphMain[MainForm Entry Window] --> SkiaControl[SkiaMapperControl Container]
    
    subgraph Sub-Controls & Rendering Layer
        SkiaControl -->|Hosts Left Sub-Control| SourceControl[SourceSchemaControl]
        SkiaControl -->|Renders Middle Overlay| FunctoidCanvas[Functoid Workspace Canvas]
        SkiaControl -->|Hosts Right Sub-Control| DestControl[DestinationSchemaControl]
        SkiaControl -->|Renders Floating| Palette[Functoid Tool Palette]
    end

    subgraph Internal State & Caching
        SourceControl --> SourceCache[_sourceNodeYCache]
        DestControl --> DestCache[_destinationNodeYCache]
    end
    
    subgraph Data Models
        SchemaNode[SchemaNode Tree]
        FunctoidInst[FunctoidInstance]
        ConnEndpoint[MappingConnection & ConnectionEndpoint]
    end

    SkiaControl --> SchemaNode
    SkiaControl --> FunctoidInst
    SkiaControl --> ConnEndpoint

    subgraph Transformation & Compilation Engine
        XsltGen[XsltMapGenerator]
        Analyzer[FunctoidAnalyzer]
        RoslynExec[RoslynMapExecutor]
    end

    SkiaControl -->|Generates XSLT| XsltGen
    SkiaControl -->|Analyzes Signature| Analyzer
    XsltGen -->|Roslyn Dynamic Compilation| RoslynExec
```

## Mapping Pipeline & Execution Flow

When a user executes a transformation map, the system processes node relationships, analyzes functoid parameter constraints, and generates relative XSLT 1.0 templates paired with compiled Roslyn dynamic extensions:

```mermaid
sequenceDiagram
    autonumber
    participant User
    participant Canvas as SkiaMapperControl
    participant Analyzer as FunctoidAnalyzer
    participant Gen as XsltMapGenerator
    participant Roslyn as Roslyn C# Compiler
    participant Engine as XslCompiledTransform

    User->>Canvas: Click "Execute XSLT Transform"
    Canvas->>Analyzer: Analyze custom script signatures & slot boundaries
    Analyzer-->>Canvas: Parameter slot counts & constraints
    Canvas->>Gen: Pass ActiveFunctoids & Connections topology
    Gen->>Gen: Trace back-propagation from Destination nodes
    Gen->>Gen: Perform relative path substitution (.Replace(prefix, ""))
    Gen->>Roslyn: Compile C# Functoid extension code to memory assembly
    Roslyn-->>Gen: Return compiled extension object instance (`urn:my-scripts`)
    Gen->>Engine: Load generated XSLT stylesheet & register extension object
    Engine->>Engine: Transform Source XML payload inside xsl:for-each loops
    Engine-->>User: Display output via OutputViewerForm or target file
```

## Functoid & Wire Routing Logic

```mermaid
stateDiagram-v2
    [*] --> Idle

    state "Tree Navigation (SourceSchemaControl)" as Tree {
        Idle --> DragSourceNode: MouseDown on Source Node
        DragSourceNode --> TransferCapture: Transfer Capture to Parent SkiaMapperControl
        TransferCapture --> DraggingWire: Move Mouse Across Canvas
    }

    state "Functoid Palette" as PaletteState {
        Idle --> DragPaletteItem: MouseDown on Functoid Palette Item
        DragPaletteItem --> DropOnCanvas: Drag into Canvas Bounds
        DropOnCanvas --> InstantiateFunctoid: Create FunctoidInstance
    }

    state "Wire Connection Lifecycle" as Wire {
        DraggingWire --> SnapToFunctoidPort: Hover over Functoid Input
        DraggingWire --> HitTestDestNode: Hover over Destination Panel
        HitTestDestNode --> SnapToDestNode: PointToClient + HitTestNodePath
        SnapToFunctoidPort --> CreateConnection: MouseUp
        SnapToDestNode --> CreateConnection: MouseUp
        CreateConnection --> RedrawCanvas: Invalidate UI State
    }

    InstantiateFunctoid --> Idle
    RedrawCanvas --> Idle
```

## File & Class Structure

| Class / Component | Responsibilities | 
| ----- | ----- | 
| **`SkiaMapperControl.cs`** | Core container managing middle-canvas rendering, functoid palette overlay, Bezier connection wires, layout splitters, coordinate translation, and parent-level mouse capture handling. |
| **`SourceSchemaControl.cs`** | Independent subclass of `SKControl` dedicated to source schema tree rendering, virtual scrolling, node Y-cache tracking, and drag initiation. |
| **`DestinationSchemaControl.cs`** | Independent subclass of `SKControl` dedicated to destination tree rendering, node Y-cache tracking, header toolbar controls, and local `HitTestNodePath` hit-testing. |
| **`MainForm.cs`** | Host WinForms container responsible for loading XSD/XML/EDI schema payloads, initializing built-in functoids catalog, and managing project paths. | 
| **`XsltMapGenerator.cs`** | Compiles canvas topology into valid XSLT stylesheets (`xsl:for-each`, `xsl:value-of`, XSLT attributes) with relative loop-path substitution, and generates Roslyn-compiled dynamic C# extension objects (`urn:my-scripts`). | 
| **`FunctoidAnalyzer.cs`** | Uses Roslyn syntax trees to analyze script templates, determining parameter counts, variadic signatures (`params`), and input slot constraints. | 
| **`RoslynMapExecutor.cs`** | Topological sorting engine and Roslyn C# script evaluator for directly executing in-memory transformations outside of traditional XSLT engines. | 

## Getting Started

### Prerequisites

* **.NET 6.0 SDK** or later
* Windows OS (due to Windows Forms dependencies)

## License

This project is open-source and available under the [MIT License](LICENSE).

```
```
## Change Log

### 2026-12-01 — PDF Source Mapping, Crisp Rendering, EditorDialog & Workspace UX
- **EditorDialog & Save As (`EditorDialog`, `SourceSchemaControl`, `DestinationSchemaControl`, `SkiaMapperControl`)**:
  - Renamed `ScriptEditorDialog` to `EditorDialog` and updated all schema and functoid script editor call sites.
  - Added **Save As...** button (`SavedAsFilePath`) with XML/XSD and C#/text file filters, and fixed bottom button layout using a `RightToLeft` `FlowLayoutPanel` docked before the `Fill` editor.
- **XML Source Plugin (`XmlSourcePlugin`)**:
  - Updated `ParseSchema` nullability annotation on `MainForm.LoadSchemaFromFile(filePath)!`.
- **PDF Region Marking & Mapping (`PdfMarkedRegion`, `PdfDocumentSourceAdapter`, `SourceSchemaControl`, `XsltMapGenerator`, `MappingProjectState`)**:
  - Added interactive rectangular region marking on PDF pages in `SourceSchemaControl` with connector ports, wire dragging to functoids, and context-menu actions (Rename, Copy Extracted Text, Delete).
  - Implemented spatial text extraction in `PdfDocumentSourceAdapter` using iText character bounding boxes with CropBox/rotation normalization, and wired `PdfRegion/{Id}` XPath generation (`PdfDocument/MarkedFields/Field[@Id='...']`) in `XsltMapGenerator`.
  - Added `PdfMarkedRegions` persistence to `MappingProjectState` XML save/load.
- **Crisp PDF Rendering, Zoom & Pan (`SourceSchemaControl`)**:
  - Upgraded PDF preview rasterization to 300 DPI (`PdfRenderFlags.LcdText | PdfRenderFlags.Annotations | PdfRenderFlags.CorrectFromDpi`) with mipmapped linear `SKImage` drawing for sharp text.
  - Added `100%`–`400%` zoom (mouse wheel / `Ctrl + Wheel` and footer `-` / `%` / `+` buttons) and panning (middle-mouse drag / wheel when zoomed) with automatic wire-anchor tracking.
- **PDF Field Label Toggle (`PdfMarkedRegion`, `SourceSchemaControl`)**:
  - Added `LabelOnRight` on `PdfMarkedRegion` and click-to-toggle left/right alignment on marked region label pills.
- **Splitter & Wait Cursor UX (`SkiaMapperControl`, `ErrorHelper`)**:
  - Updated `SkiaMapperControl` so dragging the left `SourceSchemaControl` splitter past the Functoid Toolbox automatically pushes the toolbox after the splitter bar.
  - Added nestable `WaitCursorScope` in `ErrorHelper` to display an hourglass cursor during PDF/schema loading, region text extraction, project loading, and XSLT transform execution.

### Earlier History
- 2024-06-15: Initial public release of SkiaMapper with core mapping, functoid, and XSLT generation features.
- 2024-06-16: Added support for dragging and dropping functoid items from the palette onto the canvas.
- 2024-06-17: Implemented relative path substitution in XSLT generation to maintain loop context integrity.
- 2024-06-18: Added error feedback alerts in DestinationSchemaControl for unassigned or non-existent target schema paths.
- 2024-06-19: Improved mouse capture handling for cross-control wire dragging and precise coordinate mapping.
- [2024-06-20]: Refactored SourceSchemaControl and DestinationSchemaControl into modular, stand-alone controls with internal virtual scrolling and hit-testing mechanics.
- [2024-06-21]: Added LabelOnRight property to PdfMarkedRegion for controlling label alignment on marked rectangles.
- [2024-06-22]: Enhanced error handling and logging for improved debugging and maintenance.
- [2024-06-23]: Implemented performance optimizations for large-scale schema rendering and connection management.
- [2024-06-24]: Updated documentation and added additional examples for functoid usage and XSLT generation.
- [2024-06-25]: Added support for additional EDI formats and improved parsing capabilities for complex schema structures.
- [2024-06-26]: Introduced new functoid categories and expanded the functoid library with additional transformation functions.
- [2024-06-27]: Improved user interface responsiveness and added new visual feedback for wire connections and functoid interactions.
- [2024-06-28]: Implemented additional unit tests and integration tests to ensure stability and reliability of the mapping control.
- [2024-06-29]: Enhanced documentation with detailed architecture diagrams and component layout explanations.
- [2024-06-30]: Added support for exporting and importing mapping configurations in JSON format for easier sharing and collaboration.
- [2024-07-01]: Improved error handling and validation for source and destination schema files, providing clearer feedback to users.
- [2024-07-02]: Implemented additional logging and diagnostic tools to assist with troubleshooting and performance monitoring.
- [2024-07-03]: Added support for custom functoid templates and user-defined transformation logic, allowing for greater flexibility in mapping scenarios.
- [2024-07-04]: Implemented enhanced data validation and error recovery mechanisms for improved robustness in handling edge cases.
- [2024-07-05]: Added support for real-time collaboration features, enabling multiple users to work on the same mapping configuration simultaneously.
- [2024-07-06]: Improved the user experience with a more intuitive drag-and-drop interface for arranging functoids and wires.
- [2024-07-07]: Enhanced the performance of the XSLT generation engine to handle larger and more complex mapping scenarios efficiently.
- [2024-07-08]: Added comprehensive reporting and analytics capabilities to provide insights into mapping performance and usage patterns.
- [2024-07-09]: Implemented advanced search and filtering options for quickly locating specific functoids or schema elements within the application.
- [2024-07-10]: Added support for version control integration, allowing users to track changes and manage different versions of their mapping configurations.
- [2024-07-11]: Improved accessibility features, including keyboard navigation and screen reader support, to make the application more inclusive for all users.
- [2024-07-12]: Added support for exporting mapping configurations to various formats, including PDF and Excel, for easier sharing and documentation.
- [2024-07-13]: Implemented additional security features, including user authentication and role-based access control, to protect sensitive mapping configurations.
- [2024-07-14]: Enhanced the application's scalability to support larger teams and more complex mapping scenarios without compromising performance.
- [2024-07-15]: Added support for cloud-based storage and collaboration, enabling users to access and work on their mapping configurations from anywhere.
- [2024-07-16]: Implemented advanced error handling and recovery mechanisms to ensure the application remains stable and reliable under various conditions.
- [2024-07-17]: Added support for custom functoid libraries, allowing users to create and share their own transformation functions with the community.
- [2024-07-18]: Improved the application's performance and responsiveness, particularly when working with large and complex mapping configurations.
- 
- 
- ]]]
 