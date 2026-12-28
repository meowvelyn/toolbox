# Avatar Toolbox

## Install with VRChat Creator Companion

Use the repository URL from the [VPM listing repository](https://github.com/meowvelyn/vpm)
under **Settings → Packages → Add Repository**, then add **Avatar Toolbox**
to your avatar project. The listing is hosted on Cloudflare Workers with a custom domain.

## Package

This VPM package combines the Avatar template’s 13 editor scripts with their
existing menu commands. The package targets Unity 2022.3.22f1 and declares
the VRChat Avatars SDK dependency in `package.json`. NDMF is optional.
With NDMF installed, the screenshotter can process avatar clones before capture.
Without NDMF, it captures the model directly. The optional integration targets
NDMF 1.14.8 and compatible versions.

For a local install, add this directory as a local package in VCC or place
it in the project's `Packages/net.lynuwu.toolbox` directory.
Import **Avatar Toolbox Examples** from the package's Samples section to
work with editable copies of the sample assets.

When migrating an older Avatar template, replace the old Toolbox package
and remove the old script copies and their `.meta` files from
`Assets/!!! Evelyn/Editor`. Keep the surrounding assets.

Generated outfit clips and submenu assets use unique paths. Regenerating an
Int Layer with its existing expression submenu updates the generated toggle
values to match the current clip order.

The example controller is completely assembled with the provided tools.

**Note:** Ensure that "Write defaults" are enabled; otherwise, the tools will not work.

## AutoFaceCenter

Add **Auto Face Center** to a Camera in Edit Mode. It frames the first active
VRChat avatar in that scene when added. Click **Center Face** after changing
the pose, outfit or camera angle. Undo restores a manual framing change.

Enable **Live Update** to follow pose, outfit and target changes in either
mode in Edit Mode. It defaults to off. **Refresh Rate** targets 10 Hz
(default), 24 Hz, 30 Hz or 60 Hz. Actual cadence depends on editor load. When
the camera, target and pose stay still, it skips reframing. Camera and
target movement in world space can reuse the previous mesh measurements.
Click **Center Face** to force a fresh measurement. Automatic
changes do not create individual Undo entries. Turn it off to keep the last
framing and adjust the camera manually.

Live Update reuses bounds for unchanged meshes. On readable skinned meshes
it tracks bones with nonzero vertex weights. When weights are unavailable
it checks all assigned bones. Moving, rotating or scaling the avatar root
triggers a full measurement.

Toggle **Lock Size** to keep aiming while you edit the Camera's Orthographic
Size. This applies to manual and live framing. Unlock to resume automatic
fitting on the next live refresh or click **Center Face**. With size locked,
an explicit target or a valid face mesh and eye pair allow the camera to
aim without baking meshes.

**Center** aligns the camera with the target on world X and Y, sets world rotation
to (0, 180, 0), and keeps at least one metre of distance on positive Z.
**Look At** rotates the camera in place, even when closer than one metre.
**Avatar Override** selects the descriptor for automatic targeting and mesh bounds.
It defaults to the first active avatar in the scene. **Target Override** supplies
an explicit aim point in either mode. Without an avatar, an explicit target
still works and the camera keeps its current orthographic size.

The component uses the eye midpoint when available. It looks for face tracking
meshes, the lip sync mesh, then a skinned mesh named `Body`. Without a mesh
it uses the center of the available humanoid head and eye bones.
It fits the highest active mesh bound among the descriptor's descendants to
95% of the frame height. This includes accessories and excludes renderers
on the descriptor itself or elsewhere in the scene.
The component runs only in Edit Mode and is excluded from player builds.

If upgrading from a standalone copy, remove `Assets/AutoFaceCenter.cs` and
its `.meta` before installing the package. The package preserves its script GUID.

## Create Int Layer

Animations added in the Create Int Layer are arranged in order. 
Element 0 has an int value of 1, and so on. Please keep this in mind.

## Create Bool Layers

For each animation in the Create Bool Layers, one layer is created. The layer and parameter will have the same name as the animation.

## Subfolder Naming for the Parts Folder

The subfolder naming scheme for the Parts folder should follow the format `#.*`. Please use the same format for your own projects.

### Example of Valid Subfolder Names:
0. default
1. Folder two
2. Folder3
...
255. folder.name

The number in the name of the subfolder is equivalent to the Int value set for the transition to the selected animation(s) in the subfolder.
Index 0 is the default outfit and has no Enable toggle.
**Important:** VRChat does not allow an Int value to exceed 255.
