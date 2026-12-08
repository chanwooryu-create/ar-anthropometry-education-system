# AR Anthropometry Education System (HoloLens 2)

## Overview

This repository contains the Unity C# source code of an augmented reality (AR)
anthropometry education system that ran on Microsoft HoloLens 2. The application
overlaid body landmarks and measurement paths on a physical mannequin, provided
landmark and path tutorials, and recorded learners' landmark picks and drawn
measurement paths for comparison with reference values. Several headsets were
synchronized through a WebSocket server.

Only source code and two project description files were included. The Unity scenes,
prefabs and other assets required to build the application were not included
(see "Not included").

## Files

| File | Role |
|---|---|
| `Assets/Scripts/BodyAnalyzerHoloLens.cs` | Main controller. Loaded landmark and path definitions from `Resources/Mannequin_Surface.txt`; ran the landmark tutorial, path tutorial, landmark picking and path drawing tasks; implemented three path input modes (Freehand, Pin & Wrap, Girth Tape); exchanged state with the WebSocket server; logged network round-trip time and frame rate. |
| `Assets/Scripts/BodyLandmark.cs` | Data class for one landmark (name, description, position). A `[구성]` description tag marked construction-only landmarks that were hidden from the interface. |
| `Assets/Scripts/BodyPath.cs` | Data class for one measurement path (name, description, reference length in mm, landmark names, path points). Computed the absolute difference between a drawn polyline and the reference length. An `[E]` tag marked education-only paths. |
| `Assets/Scripts/PathToolkit.cs` | Post-processing of drawn paths (Laplacian smoothing with fixed end points, uniform resampling, polyline length) and `SurfaceGrid`, a uniform grid for closest-point queries on the mannequin mesh. |
| `Assets/Scripts/TapeMeasureToolkit.cs` | Geometry for the tape-measure input modes: `MeshGeodesic` (Dijkstra shortest path on the mesh vertex graph, relaxed onto the surface) for Pin & Wrap, and `PlaneCutter` (plane-mesh intersection contour) for Girth Tape; also a tick texture for the tape line. |
| `Assets/Scripts/PointerClickHandler.cs` | Hand input on the mannequin through MRTK3 ray (pinch) and poke interactors; filtered drawn points with a One-Euro filter and forwarded them to the main controller. |
| `Assets/Scripts/ExperimentLogger.cs` | Appended timestamped event rows to a CSV file in `Application.persistentDataPath`. |
| `Assets/Scripts/FiducialMarker.cs` | Camera-facing cross marker placed at a fixed point in the mannequin coordinate frame, used to check spatial registration. |
| `Assets/Scripts/Billboard.cs` | Rotated an object to face the main camera every frame. |
| `Assets/Scripts/LandmarkButtonIndex.cs` | Attached to a uGUI button; passed a landmark index to the main controller. |
| `Assets/Scripts/LandmarkLabelController.cs` | Connected the close button of a landmark label to the main controller so that closing was synchronized. |
| `Assets/Scripts/PathLabelController.cs` | Same as above for path labels. |
| `Assets/Scripts/Plugins/BodyAnalyzer.cs` | Earlier single-file controller (tutorials, landmark and path picking, WebSocket client). It was not referenced by the other scripts. |
| `Packages/manifest.json` | Unity package manifest of the project. |
| `ProjectSettings/ProjectVersion.txt` | Unity editor version of the project. |

## Requirements

- Unity 2022.3.62f3 (from `ProjectSettings/ProjectVersion.txt`)
- Packages listed in `Packages/manifest.json`, including:
  - Mixed Reality Toolkit 3 (`org.mixedrealitytoolkit.core`, `.input`, `.spatialmanipulation`,
    `.uxcore`, `.uxcomponents`, `.uxcomponents.noncanvas` 4.0.0-pre.1; `.standardassets` 3.1.0)
  - MRTK Graphics Tools 0.5.12
  - Mixed Reality OpenXR Plugin 1.11.2 and Unity OpenXR 1.14.3
  - Vuforia Engine 11.4.4
  - TextMeshPro 3.0.7
- websocket-sharp (`WebSocketSharp` namespace) as a managed plugin
- Microsoft HoloLens 2

Several packages in the manifest were referenced as local `.tgz` files, which were not
included; they must be obtained from their distributors.

## Not included

- Vuforia Engine package and license key
- Model Target data and the mannequin mesh
- Landmark and path definition file (`Resources/Mannequin_Surface.txt`)
- Unity scenes, prefabs and materials
- Fonts
- websocket-sharp binary
- The WebSocket synchronization server

The server address in the source code was replaced with `ws://SERVER_ADDRESS:PORT`.
Set it to the address of your own server before building.

## Usage

No license is granted at this time. For permission to use this code, please contact the repository owner.

## Citation

Citation information will be added upon publication.
