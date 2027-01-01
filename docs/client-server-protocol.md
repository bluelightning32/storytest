# Vintage Story Client-Server Message Flow

Vintage Story uses a **server-authoritative** architecture in both multiplayer and singleplayer. Even a local singleplayer world runs an embedded server that talks to the client over in-memory packets. Understanding what the server and client exchange explains how asset loading, world replication, block edits, and graphical user interface (GUI) dialogs behave in tests using StoryTest's [TestServer](../src/TestServer.cs), [TestClient](../src/TestClient.cs), or [MockNetConnection](../src/MockNetConnection.cs).

This guide gives a high-level overview of the authority boundary, the startup asset handshake, server-to-client world updates, client-to-server player actions, and how those boundaries shape StoryTest tests.

---

## 1. The Authority Boundary

Vintage Story splits **world simulation and asset definitions** on the server from **rendering and player input** on the client. The server holds the single source of truth for the world and its content definitions. The client keeps a local replica of nearby chunks, entities, and inventories so it can draw frames smoothly and detect what the player is pointing at.

| Responsibility | Server (`ICoreServerAPI`) | Client (`ICoreClientAPI`) |
| --- | --- | --- |
| **Asset definitions** | Loads block, item, entity, and recipe JSON files, applies [JSON patches](https://wiki.vintagestory.at/Modding:JSON_Patching) (files that edit other JSON definitions at load time), expands [`*ByType` variant rules](https://wiki.vintagestory.at/Modding:Variants) (maps that turn one template file into many concrete variants), and assigns numeric IDs. | Receives the server's resolved catalog over the network and pairs each entry with local 3D model and image files. |
| **World state** | Owns the authoritative chunks, [block entities](https://wiki.vintagestory.at/Modding:Block_Entity) (per-block state and logic, such as chest contents), entities, physics, lighting, calendars, land claims, and savegames. | Maintains a replicated copy of nearby chunks, entities, and inventories for drawing the world and for **input picking** (tracing a ray from the player's crosshair to see which block or entity is targeted). |
| **Player actions** | Validates reach, permissions, land claims, and item rules; applies accepted edits and broadcasts the results. | Captures keyboard and mouse input, optionally previews the visual result locally, and sends **action requests** to the server. |
| **Visuals and UI** | Performs no rendering or UI layout. | Performs **tessellation** (turning JSON [shapes](https://wiki.vintagestory.at/Modding:CompositeShape) into 3D triangle meshes), packs [textures](https://wiki.vintagestory.at/Modding:Textures) into combined image sheets called **texture atlases**, plays client effects, and draws GUI dialogs. |

Because the server is authoritative, messages flow in two distinct directions. The server pushes resolved definitions, world updates, and dialog triggers downward, while the client sends join requests, movement state, and action requests upward. Local edits made only to the client's replicated chunks never travel upward automatically; the server must receive an action request and accept it before the real world changes.

### Example: Joining a Server and Opening a Chest

Tracing a short session—joining a world and right-clicking a nearby chest—illustrates how those two message directions alternate:

1. **Client → Server (join request)**: The client sends the player's identity and requests to join the world.
2. **Server → Client (resolved definitions)**: The server sends back its resolved catalog of blocks, items, entities, and recipes. The client then reads the shape and texture files named by those definitions from its own local game and mod folders rather than downloading them over the network.
3. **Server → Client (world updates)**: The server streams nearby terrain chunks, the chest's block-entity state, and the player's inventory so the client can build its local replica and draw the scene.
4. **Client → Server (movement state)**: As the player walks up to the chest, the client reports the player's position so the server can later check reach.
5. **Client → Server (action request)**: When the player right-clicks, the client uses input picking to find the targeted block's coordinates, hit face, and hit point. It sends a generic hand-interaction request packet stating that the player started using the block at that location. The client does not open the chest dialog on its own.
6. **Server → Client (dialog trigger and inventory update)**: Because the request only names a location and action, the server checks reach and permissions, then looks up which block sits there in its authoritative world. Finding a chest, the server runs that block's interaction handler (`Block.OnBlockInteractStart`), which opens the chest's block-entity inventory. It then sends back a block-entity message along with the chest's contents, and only then does the client open the chest GUI dialog on screen.

---

## 2. Startup Handshake and Asset Definitions

Before a client can render terrain, build a single 3D block mesh, or interact with the world, it completes a four-stage startup handshake with the server:

1. **Identification**: The server sends its version, world configuration, and map size, and the client sends its player identity and join request.
2. **Asset catalog download**: The server transmits world metadata and the full resolved catalog of blocks, items, entities, and recipes.
3. **Local visual assembly**: Using that catalog, the client loads the shape and texture files each entry names from disk, packs textures into atlases, and prepares its 3D shape tessellator.
4. **Initial world load**: The server streams initial terrain chunks, player data, and inventories, then signals that level initialization is complete so the client can report that it is loaded and playing.

### Which Side Loads Which Assets

Vintage Story's [asset system](https://wiki.vintagestory.at/Modding:Asset_System) groups game and mod files into categories (`AssetCategory`), each tagged for the server, the client, or both:

- **Server-only (`EnumAppSide.Server`)**: `blocktypes`, `itemtypes`, `entities`, `recipes`, and `worldgen`. Only the server parses these JSON definitions. It sends the resolved blocks, items, entities, and recipes to clients during startup, while `worldgen` stays strictly on the server.
- **Client-only (`EnumAppSide.Client`)**: `shaders`, `shaderincludes`, `music`, and `dialog`. Only the client loads rendering programs (shaders), background music, and dialog layouts; the server ignores these folders completely.
- **Both sides (`EnumAppSide.Universal`)**: `config`, `lang`, `patches`, `worldproperties`, `sounds`, `shapes`, and `textures`. Both sides read shared configuration, translations (`lang`), reusable variant property lists (`worldproperties`), and JSON `patches`, with each side applying patches targeting its own loaded categories. Both also index `shapes`, `sounds`, and `textures`. For instance, the server reads `shapes` for certain collision hitboxes and reads `textures/environment/sunlight.png` for daylight calculations, while texture atlases and 3D meshing still run only on the client.

### Server-Authored Definitions and Client Asset Assembly

Because `blocktypes`, `itemtypes`, `entities`, and `recipes` are server-only, the server resolves them during startup before any client can use them. Its asset loaders apply JSON patches and expand variant groups (combinations of materials or states) alongside `*ByType` rules into concrete entries. They then compute runtime properties and assign every block and item a numeric ID.

The server serializes that resolved catalog into an asset packet and sends it to the client. Until that packet arrives, the client has no block registry and does not know which shape files, layered textures (base textures combined with overlays), or numeric IDs exist. Once the catalog is decoded, the client loads the `shapes/*.json` and `textures/*.png` files named in those definitions from disk. It then packs those images into separate block, item, and entity texture atlases and initializes `ICoreClientAPI.Tesselator` for 3D meshing.

StoryTest follows this same architecture by always pairing [TestClient](../src/TestClient.cs) with a [TestServer](../src/TestServer.cs). Even on a lightweight Tier 1 server (`ServerOptions.AssetsOnly()`, which loads assets with no chunks or live player), `TestServer` resolves the mod and allowlisted vanilla JSON files into the server asset catalog. `TestClient` decodes that catalog directly from memory rather than parsing block and item JSON from disk, so client shape tessellation and texture atlases behave the same way they do in a live game.

---

## 3. World Synchronization (Server to Client)

After startup finishes, the server continuously streams authoritative state updates to keep each client's local replica current:

- **Chunks and map data**: Streams compressed 32×32×32 terrain chunks, map regions, and block-entity state as chunks load or the player moves.
- **Incremental block and lighting updates**: Broadcasts accepted block placements, breaks, replacements, and block-damage progress to nearby clients. Whenever the server rejects a client's locally predicted edit, it sends back the real block to overwrite the client's local copy.
- **Entities and player state**: Synchronizes entity spawns, movement, [watched attributes](https://wiki.vintagestory.at/Modding:Entity_instance_attributes) (key-value trees on entities that automatically sync from server to client), health, game mode, and privileges.
- **Inventories, calendar, and access rules**: Replicates container contents, player inventory slots, in-game time, and land-claim boundaries.
- **Effects, chat, and errors**: Triggers client-only sounds and particles, delivers chat messages, and reports rejections such as land-claim denials.
- **Liveness and custom payloads**: Sends keepalive pings to detect disconnected clients and delivers block-entity or mod-defined custom packets—for example, telling a client to open a chest's inventory dialog.

---

## 4. Player Action Requests (Client to Server)

Clients never directly mutate server state. Instead, player input becomes typed request packets that the server validates before modifying the world:

- **Movement and selection state**: Reports movement keys, active hotbar slot, tool mode, and User Datagram Protocol (UDP) position updates so the server can evaluate reach, physics, and held items.
- **Block breaking and placement**: Requests breaking a targeted block, placing the held block, or removing a decor face (such as wallpaper or lichen attached to a block side).
- **Block and entity interactions**: Reports right-click use against a block, entity, or held item across [interaction phases](https://wiki.vintagestory.at/Modding:Right_click_events) (start, step, cancel, and stop—encoded via `EnumHandInteractNw`, such as `StartBlockUse` through `CancelBlockUse`).
- **Inventories, chat, and custom channels**: Sends inventory slot clicks, dialog open/close notices, chat commands, mod network-channel packets, and keepalive ping replies.

### Block Edits, Local Prediction, and Server Validation

Calling `client.World.BlockAccessor.BreakBlock(...)` or `SetBlock(...)` only changes the client's local chunk copy. On the client side, the block-accessor hooks that notify neighbors or broadcast edits do nothing. No packet reaches the server, no drops or neighbor updates run there, and the next server update overwrites the local edit.

In a live game, breaking or placing a block is driven by the client's mouse-input handler rather than direct `BlockAccessor` calls. When a player finishes breaking a block (or right-clicks to place one), that input handler runs the local block callback (`Block.OnBlockBroken` or `Block.TryPlaceBlock`) on the client's chunk copy for instant visual feedback (*local prediction*). It then sends a client request packet carrying a **`BlockSelection`** to the server.

The `VintagestoryAPI` interfaces (`ICoreClientAPI` and `IClientNetworkAPI`) do not expose a direct method to send a block break-or-place packet. Mods using only `VintagestoryAPI` toggle `Api.Input.InWorldMouseButton.Left` or `Right` while aimed at the target block so the input handler runs prediction and sends the request.

Code that also references `VintagestoryLib`—including tests using `TestClient.Client`—can call the client's public `OnPlayerTryDestroyBlock(BlockSelection)` or `OnPlayerTryPlace(BlockSelection, ref string)` methods directly without reflection. In a live game, the client's input picker updates `EntityPlayer.BlockSelection` on every frame before those methods run, so the stored selection always matches the parameter. Because Vintage Story's client access check—and `OnPlayerTryPlace`'s neighbor update—reads that stored field instead of the parameter, direct callers must set it first. Assign the same `BlockSelection` to `client.World.Player.Entity.BlockSelection` (or `client.Client.BlockSelection`) before calling `OnPlayerTryDestroyBlock` or `OnPlayerTryPlace`.

That `BlockSelection` snapshot records the targeted block's `Position`, hit `Face`, exact `HitPosition`, sub-block hitbox index (`SelectionBoxIndex` and `SelectionBoxId`), and whether placement offset onto an adjacent cell (`DidOffset`). The server then validates every rule before touching the authoritative world:

1. **Permissions and anti-abuse**: Rejects spectators, checks reach from the player's server-side position, and tests land claims and privileges. If a check fails, the server sends back the real block to undo the client's visual prediction along with an in-game error message.
2. **Placement and sub-block semantics**: Uses `Face`, `HitPosition`, `SelectionBoxIndex`, `SelectionBoxId`, and `DidOffset` to pick block orientation (such as which direction a chest faces) and target decor or multi-hitbox blocks like stairs. Those same fields determine whether a placed block offsets onto the neighboring cell or replaces a block such as tall grass.
3. **Authoritative simulation**: Verifies the player's active hotbar item and player-hitbox overlap, then runs `Block.TryPlaceBlock` or `Block.OnBlockBroken`. It next triggers neighbor updates, consumes survival items or spawns drops, and broadcasts the accepted change to nearby clients.

Block interactions follow the same server-validation flow, except that public client APIs expose a direct network call for them. Calling `IClientNetworkAPI.SendHandInteraction` (or holding `Api.Input.InWorldMouseButton.Right` while aimed at a block) sends a hand-interaction packet carrying a `BlockSelection`. The server checks reach and `EnumBlockAccessFlags.Use` permissions, then invokes `Block.OnBlockInteractStart`. For an openable container such as a chest, the server opens the container inventory and sends back a block-entity message and inventory contents that open `GuiDialogBlockEntityInventory` on the client.

---

## 5. Practical Implications for StoryTest

Aligning each test with Vintage Story's authority boundary keeps test suites fast and realistic:

- **Testing server-side world or mod rules**: Use [TestServer](../src/TestServer.cs) alone. Calling `server.World.BlockAccessor.SetBlock`, `BreakBlock`, or StoryTest's `FillBlocks` helper mutates authoritative world state directly.
- **Testing 3D block shapes and texture atlases**: Pair [TestClient](../src/TestClient.cs) with a Tier 1 `ServerOptions.AssetsOnly()` server. `TestServer` resolves the JSON definitions without booting chunks or background threads, allowing `TestClient` to tessellate shapes and pack textures without a window.
- **Testing player interactions and GUI flows**: Pair [TestClient](../src/TestClient.cs) with a Tier 2 `ServerOptions.EmptyWorld()` (or higher) server. Rather than editing `client.World.BlockAccessor`, call `TestClient.RightClick` (for held items, blocks, or entities) or standard client action APIs such as `Api.Network.SendHandInteraction` (with a `BlockSelection`), `Api.Input.InWorldMouseButton`, or registered dialogs. Then alternate server and client ticks with `SyncWithServer`, `StepUntil`, or `StepTicks`.
- **Testing raw packets without a client**: Pass a [MockNetConnection](../src/MockNetConnection.cs) to `TestServer.ConnectPlayer` to assert on server-to-client packets and inject client-to-server packets directly.

For setup steps and code examples, see the [User Guide](user-guide.md). For how StoryTest configures offscreen graphics and in-memory disk I/O inside `TestServer` and `TestClient`, see [Internal Architecture & Fake Subsystems](architecture.md).
