using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ClientPlugin.UI;
using Sandbox.Definitions;
using Sandbox.Engine.Physics;
using Sandbox.Engine.Utils;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using Sandbox.ModAPI;
using VRage;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.Utils;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The editor itself: a full screen mod screen that owns keyboard and mouse input while open,
/// drives the spectator camera as a CAD-style orbit camera and draws the editor UI.
/// Building goes through the game's own block builder, aimed with the mouse instead of the crosshair.
/// </summary>
public sealed class ShipyardScreen : MyModScreen
{
    private readonly OrbitCamera camera = new OrbitCamera();
    private readonly BlockPicker picker = new BlockPicker();
    private readonly Ui ui = new Ui();
    private readonly MouseRayPlacementProvider placement = new MouseRayPlacementProvider();
    private readonly ToolbarStrip toolbar;
    private readonly Selection selection = new Selection();
    private readonly SelectTool selectTool;
    private readonly PropertiesPanel properties;
    private readonly TransformTool transform;
    private readonly SelectionCommands commands;
    private readonly UndoTool undo;
    private readonly ClipboardTool clipboard;
    private readonly PaintTool paint;
    private readonly PaintPanel paintPanel;
    private bool paintPanelShown;
    private readonly SubassemblyTool subassemblies;

    private PalettePanel palette;
    private readonly EditFocus focus = new EditFocus();
    private readonly ExplorerPanel explorer = new ExplorerPanel();
    private float previousIntersectionDistance;
    private bool placerWasInHand;

    // The game's HUD notifications are not drawn under the editor, so it shows its own messages
    private const int VariantPaneMilliseconds = 2500;
    private int variantPaneUntil;

    private string message;
    private Color messageColor;
    private int messageUntil;

    private MyCameraControllerEnum previousCameraMode;
    private MatrixD previousSpectatorView;

    private DragMode drag;
    private Vector2 dragAnchor;

    // The toolbar's dropdown menus, and where their buttons were drawn. A click that closes a menu does nothing else.
    private Menu openMenu;
    private bool menuClosedThisFrame;
    private readonly Dictionary<Menu, RectangleF> menuButtons = new Dictionary<Menu, RectangleF>();
    private readonly SymmetryMenu symmetryMenu;

    /// <summary>A dropdown menu's size and contents.</summary>
    private readonly record struct MenuLayout(float Width, int Rows, Action<RectangleF, float> Draw);

    private enum Menu
    {
        None,
        View,
        Scene,
        Symmetry,
    }

    private enum DragMode
    {
        None,
        Orbit,
        Pan,
    }

    public ShipyardScreen()
        : base("Shipyard")
    {
        toolbar = new ToolbarStrip(text => ShowMessage(text, Color.OrangeRed));
        selectTool = new SelectTool(selection, focus);
        properties = new PropertiesPanel(selection, focus);
        transform = new TransformTool(selection, ui, ShowMessage);
        paint = new PaintTool(ui, picker, () => transform.Tool == EditTool.Paint && Builder?.IsActivated != true && !CopyPaste.IsPasting && openMenu == Menu.None,
            () => transform.SetTool(EditTool.Select), ShowMessage);
        commands = new SelectionCommands(selection, ShowMessage, DropTransientState);
        paintPanel = new PaintPanel(selection, focus, ShowMessage, DropTransientState);
        paint.ColorTaken += paintPanel.OnColorTaken;
        undo = new UndoTool(selection, ShowMessage, () => transform.HasWaitingMove && transform.TryCancel(), DropTransientState);
        properties.DeleteRequested += commands.RequestDelete;
        properties.PaintRequested += commands.Paint;
        properties.FocusRequested += Focus;
        subassemblies = new SubassemblyTool(selection, ShowMessage);
        symmetryMenu = new SymmetryMenu(ui, focus, selection);
        properties.MakeSubassemblyRequested += subassemblies.Make;
        properties.BreakUpRequested += subassemblies.BreakUp;
        explorer.SubassemblyClicked += subassemblies.Select;
        explorer.GridClicked += PickGrid;
        explorer.FocusClicked += Focus;
        focus.Changed += explorer.Invalidate;
        clipboard = new ClipboardTool(selection, transform, commands, () => picker.Block, () => placement.RayStart, ShowMessage, DropTransientState);
        properties.CopyRequested += clipboard.CopyInPlace;
        DrawMouseCursor = true;
        CloseOnEscape = true;
        SkipTransition = true;
        EnabledBackgroundFade = false;
        PausesGameInSinglePlayer = false;
    }

    #region Lifecycle

    protected override void OnOpened()
    {
        var session = MySession.Static;
        previousCameraMode = session.GetCameraControllerEnum();
        previousSpectatorView = MySpectator.Static.GetViewMatrix();
        ShipyardController.CameraBeforeEditor = (previousCameraMode, previousSpectatorView);

        // Third person movement leaves a pending "save camera settings" request that is only processed while
        // the camera is not first person. The editor's camera would process it and store third person for the
        // character, so the next load would start in third person. In first person nothing should be stored.
        if (previousCameraMode == MyCameraControllerEnum.Entity)
            ThirdPersonSaveSettingsPending(MyThirdPersonSpectator.Static) = false;

        var gameCamera = MySector.MainCamera;
        var cameraPosition = gameCamera?.Position ?? Vector3D.Zero;

        focus.Set(EditFocus.FindInView());
        var target = focus.Grid;
        if (target != null)
        {
            camera.SetFrame(target.WorldMatrix);
            camera.Pivot = target.PositionComp.WorldAABB.Center;
            camera.LookFrom(cameraPosition);
            camera.FrameBox(target.PositionComp.WorldAABB, VerticalFov);
        }
        else
        {
            var view = gameCamera?.WorldMatrix ?? MatrixD.Identity;
            camera.SetFrame(view);
            camera.Pivot = cameraPosition + view.Forward * 20;
            camera.LookFrom(cameraPosition);
        }

        // The chosen up direction, keeping the view the editor opened with
        camera.SetUp(Config.Current.CameraUp);
        MySector.ResetEyeAdaptation = true;

        session.SetCameraController(MyCameraControllerEnum.Spectator, null, camera.Position);
        camera.Apply(MySpectator.Static);

        previousIntersectionDistance = MyBlockBuilderBase.IntersectionDistance;
        placerWasInHand = BlockInHand.IsPlacerEquipped;
        UpdateRay();
        MyBlockBuilderBase.PlacementProvider = placement;

        // Grids stay in one piece while editing, they split when the editor closes
        HeldSplits.Begin();

        // Everything done to grids from here on can be undone
        UndoHistory.Recording = true;
        clipboard.Open();

        palette = new PalettePanel(BlockCatalog.Load());
        palette.BlockPicked += block => BuilderBlocks.PickTile(block, placement);

        toolbar.Open();
    }

    protected override void OnClosed(bool isUnloading)
    {
        EndDrag();
        picker.Clear();
        DropTransientState();
        paintPanel.Reset();
        selection.Clear();
        toolbar.Close();
        ShipyardController.HideBuilderGhost = false;
        ShipyardController.CameraBeforeEditor = null;
        openMenu = Menu.None;
        Scene.LightDirection = null;
        MySector.ResetEyeAdaptation = true;

        // A paste committed by the end of recording must not select on a closing screen
        clipboard.Close();
        UndoHistory.Recording = false;

        // The grids that are in pieces split now, the editor asked before closing
        HeldSplits.End(isUnloading);

        // Scene and camera choices made in the editor are kept
        try
        {
            Settings.ConfigStorage.Save(Config.Current);
        }
        catch (Exception e)
        {
            MyLog.Default.WriteLine($"{Plugin.Name}: could not save the settings: {e}");
        }

        if (!isUnloading)
        {
            // Leave the character's hand as it was before the editor opened: a block that was in hand stays in
            // hand (the builder goes back to crosshair aiming below), otherwise the hand is emptied
            if (!placerWasInHand)
                BlockInHand.PutAway();
        }

        // Back to crosshair aiming
        MyBlockBuilderBase.PlacementProvider = null;
        MyBlockBuilderBase.IntersectionDistance = previousIntersectionDistance;

        if (isUnloading)
            return;

        var session = MySession.Static;
        if (session == null)
            return;

        var controlled = session.ControlledEntity?.Entity;
        if (previousCameraMode == MyCameraControllerEnum.Entity && controlled != null)
        {
            session.SetCameraController(MyCameraControllerEnum.Entity, controlled);

            // The per-entity camera setting the game saves with the world, in case anything stored third person meanwhile
            session.SaveControlledEntityCameraSettings(isFirstPerson: true);
        }
        else if (previousCameraMode == MyCameraControllerEnum.ThirdPersonSpectator && controlled != null)
        {
            session.SetCameraController(MyCameraControllerEnum.ThirdPersonSpectator, controlled);
        }
        else
        {
            session.SetCameraController(MyCameraControllerEnum.Spectator);
        }

        // Put the spectator back where it was in every mode, so it doesn't start from the editor's view later
        MySpectator.Static.SetViewMatrix(previousSpectatorView);
    }

    protected override void OnUpdate(bool hasFocus)
    {
        focus.Update();

        selection.Prune();
        UndoHistory.Update();
        CopyPaste.Update();
        transform.Update();

        // Taking a block from the toolbar ends pasting, like in the game
        if (CopyPaste.IsPasting && Builder?.IsActivated == true)
            CopyPaste.Cancel();

        // Write the camera every frame, nothing else moves the spectator while the editor is open
        camera.Apply(MySpectator.Static);

        // The light of the scene settings follows the camera's frame (and its yaw when set to follow the camera)
        Scene.LightDirection = Config.Current.CustomLight ? Scene.ComputeLightDirection(camera, Config.Current) : null;

        // The builder falls back to crosshair aiming whenever it is deactivated
        if (MyBlockBuilderBase.PlacementProvider != placement)
            MyBlockBuilderBase.PlacementProvider = placement;

        // Where a block floats when the cursor is over empty space: at the pivot's depth,
        // or just behind the surface under the cursor so the builder's cell raycasts reach it
        var distance = picker.Grid != null
            ? Vector3D.Distance(placement.RayStart, picker.HitPosition) + 3 * picker.Grid.GridSize
            : camera.Distance;
        MyBlockBuilderBase.IntersectionDistance = (float)Math.Max(distance, 2.0);
    }

    protected override bool OnCancelling()
    {
        // Esc steps back one level: close a menu, cancel a box selection, a handle drag or a waiting move, stop
        // pasting, leave the text box, stop placing, clear the selection, then close the editor
        if (openMenu != Menu.None)
        {
            openMenu = Menu.None;
            return false;
        }

        if (selectTool.IsActive)
        {
            selectTool.Cancel();
            return false;
        }

        if (transform.TryCancel())
            return false;

        if (CopyPaste.IsPasting)
        {
            CopyPaste.Cancel();
            return false;
        }

        if (ui.KeyboardCaptured)
        {
            ui.ClearFocus();
            return false;
        }

        if (Builder?.IsActivated == true)
        {
            BlockInHand.PutAway();
            return false;
        }

        if (paint.TryCancel())
            return false;

        if (!selection.IsEmpty)
        {
            selection.Clear();
            return false;
        }

        RequestClose();
        return false;
    }

    /// <summary>Closes the editor, after asking first when grids would split (<see cref="HeldSplits"/>).</summary>
    public void RequestClose() => HeldSplits.ConfirmClose(Close, loose =>
    {
        selection.Set(loose);
        ShowMessage($"Selected the loose pieces: {Counts.Blocks(selection.Count)}", Theme.Warning, 4000);
    });

    #endregion

    #region Input

    protected override void OnHandleInput()
    {
        // The editor hotkey is handled by ShipyardController, both for opening and closing
        var input = MyInput.Static;
        menuClosedThisFrame = false;
        UpdateRay();
        transform.UpdateHover(IsMouseOverWorld && !selectTool.IsActive && openMenu == Menu.None);
        paint.Update(IsMouseOverWorld);
        HandleMouse(input);

        if (CopyPaste.IsPasting && !ui.KeyboardCaptured && !CopyPaste.HandleInput(IsMouseOverWorld))
            ShowMessage("The copy can't be pasted here", Color.OrangeRed);

        if (!ui.KeyboardCaptured)
        {
            HandleViewKeys(input);
            HandleSelectionKeys(input);
            toolbar.HandleKeys(input);
        }

        if (CanForwardToBuilder(input))
            Builder?.HandleGameInput();

        // Apply right away, so this frame already renders the new view
        camera.Apply(MySpectator.Static);
    }

    /// <summary>
    /// The game's builder reads its controls straight from the input state: left click places,
    /// right click removes, Ctrl + drag fills lines, the rotation keys rotate, and so on.
    /// It only gets input while the mouse is over the world and nothing else claimed it.
    /// </summary>
    private bool CanForwardToBuilder(IMyInput input)
    {
        return IsMouseOverWorld
               && openMenu == Menu.None
               && !menuClosedThisFrame
               && !selectTool.IsActive
               && !transform.CapturesMouse
               && !CopyPaste.IsPasting
               && !ui.KeyboardCaptured
               && !input.IsMiddleMousePressed()
               && !input.IsNewKeyPressed(MyKeys.Escape)
               // The wheel zooms the camera, the builder would also cycle block variants with it
               && input.DeltaMouseScrollWheelValue() == 0;
    }

    private bool IsMouseOverWorld => drag == DragMode.None && !ui.MouseOverUi;

    private void UpdateRay()
    {
        if (drag != DragMode.None || !MyScreenSpace.TryGetCursorPositionPixels(out var cursor))
            return;

        if (BlockPicker.TryGetRay(cursor, out var from, out var to))
            placement.SetRay(from, Vector3D.Normalize(to - from));
    }

    private void HandleMouse(IMyInput input)
    {
        if (drag != DragMode.None)
        {
            if (!input.IsMiddleMousePressed())
            {
                EndDrag();
                return;
            }

            ContinueDrag(input);
            return;
        }

        // A click or box selection in progress follows the mouse anywhere, also over the panels
        if (selectTool.IsActive)
        {
            if (Builder?.IsActivated == true || !TryGetCursor(out var held))
            {
                selectTool.Cancel();
            }
            else
            {
                selectTool.Update(input, held, () => focus.GridsWith(selection));
            }

            return;
        }

        // Handle drags and paint strokes follow the mouse anywhere, also over the panels; Shift + wheel sizes the brush
        if (transform.ContinueDrag(input) || paint.ContinueStroke(input) || paint.HandleKeys(input))
            return;

        // Ctrl + wheel steps through the variants of the block in hand wherever the cursor is, including over
        // the variant pane, which can be clicked and so counts as UI
        var wheel = Ui.WheelNotches;
        if (wheel != 0 && input.IsAnyCtrlKeyPressed() && Builder?.IsActivated == true)
        {
            BuilderBlocks.CycleVariant(wheel > 0 ? -1 : 1);
            variantPaneUntil = Now + VariantPaneMilliseconds;
            return;
        }

        // Ctrl + wheel moves the paste preview closer or further (CopyPaste.HandleInput)
        if (wheel != 0 && input.IsAnyCtrlKeyPressed() && CopyPaste.IsPasting)
            return;

        if (ui.MouseOverUi)
            return;

        if (input.IsNewMiddleMousePressed())
        {
            BeginDrag(input, input.IsAnyShiftKeyPressed() ? DragMode.Pan : DragMode.Orbit);
            return;
        }

        // A click in the world while a menu is open only closes the menu
        if (openMenu != Menu.None && (input.IsNewLeftMousePressed() || input.IsNewRightMousePressed()))
        {
            openMenu = Menu.None;
            menuClosedThisFrame = true;
            return;
        }

        // With nothing in hand the left button drags a handle under the cursor, or selects
        if (input.IsNewLeftMousePressed() && Builder?.IsActivated != true && !CopyPaste.IsPasting && !ui.IsDragging && TryGetCursor(out var cursor))
        {
            if (paint.TryPress(input) || transform.TryPress())
                return;

            // With no grid being edited yet, the first grid clicked becomes the focus
            if (focus.Grid == null && picker.Grid != null)
                Focus(picker.Grid);
            selectTool.Press(cursor, picker.Block);
            return;
        }

        // The plain wheel zooms (the game would step through block variants with it)
        if (wheel != 0)
            camera.Zoom(wheel, Config.Current.ZoomStep);
    }

    private static bool TryGetCursor(out Vector2 cursor) => MyScreenSpace.TryGetCursorPositionPixels(out cursor);

    private void HandleSelectionKeys(IMyInput input)
    {
        // The game's colour picker key, also while placing
        if (input.IsNewGameControlPressed(MyControlsSpace.COLOR_PICKER) && !selectTool.IsActive)
        {
            Painter.OpenColorPicker();
            return;
        }

        if (selectTool.IsActive || transform.CapturesMouse)
            return;

        // Undo and redo, subassemblies, also while a block is in hand
        if (undo.HandleKeys(input) || subassemblies.HandleKeys(input))
            return;

        // Copy, cut and paste, also while a block is in hand or a move waits
        if (clipboard.HandleKeys(input))
            return;

        // The tool keys. While a move waits, the other selection keys wait.
        if (transform.HandleKeys(input))
            return;

        if (Builder?.IsActivated == true || CopyPaste.IsPasting)
            return;

        if (input.IsNewKeyPressed(MyKeys.Delete))
            commands.RequestDelete();
        else if (input.IsAnyCtrlKeyPressed() && input.IsNewKeyPressed(MyKeys.A))
            commands.SelectAll(focus.GridsWith(selection));
    }

    /// <summary>Drops what only lives while the user does something: a click or box, a waiting move, the paste preview.</summary>
    private void DropTransientState()
    {
        paint.Reset();
        selectTool.Cancel();
        transform.Close();
        CopyPaste.Cancel();
    }

    private void BeginDrag(IMyInput input, DragMode mode)
    {
        drag = mode;
        dragAnchor = input.GetMousePosition();
        DrawMouseCursor = false;
        ShipyardController.HideBuilderGhost = true;
    }

    private void ContinueDrag(IMyInput input)
    {
        var delta = input.GetMousePosition() - dragAnchor;
        if (delta == Vector2.Zero)
            return;

        var config = Config.Current;
        if (drag == DragMode.Orbit)
            camera.Orbit(delta, config.OrbitSensitivity, config.InvertOrbitY);
        else
            camera.Pan(delta, ViewportHeight, VerticalFov, config.PanSensitivity);

        // Keep the hidden cursor where the drag started, so the drag never runs into the screen edge
        input.SetMousePosition((int)dragAnchor.X, (int)dragAnchor.Y);
    }

    private void EndDrag()
    {
        if (drag == DragMode.None)
            return;

        drag = DragMode.None;
        DrawMouseCursor = true;
        ShipyardController.HideBuilderGhost = false;
    }

    private void HandleViewKeys(IMyInput input)
    {
        if (input.IsNewKeyPressed(MyKeys.F) && !input.IsAnyCtrlKeyPressed() && !input.IsAnyAltKeyPressed())
        {
            FrameTarget();
            return;
        }

        var opposite = input.IsAnyCtrlKeyPressed();
        if (input.IsNewKeyPressed(MyKeys.NumPad1))
            camera.SetView(opposite ? ViewPreset.Back : ViewPreset.Front);
        else if (input.IsNewKeyPressed(MyKeys.NumPad3))
            camera.SetView(opposite ? ViewPreset.Left : ViewPreset.Right);
        else if (input.IsNewKeyPressed(MyKeys.NumPad7))
            camera.SetView(opposite ? ViewPreset.Bottom : ViewPreset.Top);
        else if (input.IsNewKeyPressed(MyKeys.NumPad5))
            camera.SetView(ViewPreset.Isometric);
    }

    #endregion

    #region Drawing

    protected override void OnDraw(float transitionAlpha)
    {
        ui.Begin();

        // The ghost block follows the cursor, hide it while the cursor is over the editor's panels and toolbar
        ShipyardController.HideBuilderGhost = drag != DragMode.None || ui.MouseOverUi;

        if (drag == DragMode.None && ui.HasMouse && !ui.MouseOverUi)
            picker.Update(ui.Mouse);
        else
            picker.Clear();

        // While placing, the builder draws its own ghost block and removal highlight
        var placing = Builder?.IsActivated == true;
        Overlay.DrawSelection(selection);
        subassemblies.DrawSelected();
        transform.Draw();
        paint.Draw();
        if (ShowsPaintPanel(placing))
            paintPanel.DrawWorld();
        if (picker.HasBlock && !placing && !selectTool.IsBoxing && !transform.IsOverHandle && !paint.InUse && !CopyPaste.IsPasting)
        {
            // Another grid is picked as a whole first
            if (selectTool.PicksWholeGrid(picker.Block))
                Overlay.DrawGridBox(picker.Grid, hovered: true);
            else if (!SubassemblyTool.DrawHover(picker.Block, MyInput.Static.IsAnyAltKeyPressed()))
                Overlay.DrawHoverWithCopies(picker.Block);
        }

        if (drag != DragMode.None)
            Overlay.DrawPivot(camera);

        // While the scene menu is open, show where the light comes from
        symmetryMenu.DrawPlanes(openMenu == Menu.Symmetry);
        if (openMenu == Menu.Scene && Scene.LightDirection.HasValue)
            Overlay.DrawLightDirection(camera, Scene.LightDirection.Value);

        var current = placing ? Builder.CurrentBlockDefinition : null;
        DrawToolbar(placing);
        if (ShowsPaintPanel(placing))
        {
            // The palette's search box must not keep the keyboard while it is hidden
            if (!paintPanelShown)
                ui.ClearFocus();
            paintPanel.Draw(ui, PaletteArea);
        }
        else
        {
            palette.Draw(ui, PaletteArea, current);
        }

        paintPanelShown = ShowsPaintPanel(placing);
        explorer.Draw(ui, ExplorerArea, focus, selection);
        properties.Draw(ui, PropertiesArea);
        transform.DrawMoveBar(ui.Screen.Y + ToolbarHeight + ui.Px(36));
        paint.DrawBar(ui.Screen.Y + ToolbarHeight + ui.Px(8));
        DrawStatusBar(placing);
        toolbar.Draw(ui, BuilderBlocks.IsActiveBlock);
        DrawVariantPane(current);
        DrawMessage(toolbar.Area.Y - ui.Px(48));
        selectTool.Draw(ui);
#if DEBUG
        BuilderDiagnostics.Draw(ui, new Vector2(PaletteArea.Right + ui.Px(10), ui.Screen.Y + ToolbarHeight + ui.Px(8)), placement);
#endif
        DrawMenus();

        ui.End();
    }

    private float ToolbarHeight => ui.Px(40);

    private float StatusBarHeight => ui.Px(28);

    /// <summary>The Paint tool's panel takes the block palette's place while the tool is chosen and no block is in hand.</summary>
    private bool ShowsPaintPanel(bool placing) => transform.Tool == EditTool.Paint && !placing && !CopyPaste.IsPasting;

    private RectangleF PaletteArea =>
        new RectangleF(ui.Screen.X, ui.Screen.Y + ToolbarHeight, ui.Px(500), ui.Screen.Height - ToolbarHeight - StatusBarHeight);

    private RectangleF ExplorerArea => new RectangleF(ui.Screen.Right - ui.Px(400), ui.Screen.Y + ToolbarHeight, ui.Px(400), explorer.Height(ui));

    private RectangleF PropertiesArea =>
        new RectangleF(ui.Screen.Right - ui.Px(400), ExplorerArea.Bottom + ui.Px(6), ui.Px(400), ui.Screen.Bottom - StatusBarHeight - ExplorerArea.Bottom - ui.Px(6));

    private void DrawToolbar(bool placing)
    {
        var height = ToolbarHeight;
        var bar = new RectangleF(ui.Screen.X, ui.Screen.Y, ui.Screen.Width, height);
        ui.Panel(bar);

        var gap = ui.Px(6);
        var buttonHeight = height - 2 * gap;
        var x = bar.X + ui.Px(14);
        var y = bar.Y + gap;

        ui.Label(new Vector2(x, bar.Center.Y), "SHIPYARD", Theme.Accent, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        x += ui.MeasureText("SHIPYARD").X + ui.Px(24);

        bool ToolbarButton(string label, string hint, bool active = false)
        {
            var width = ui.ButtonWidth(label);
            var clicked = ui.Button(new RectangleF(x, y, width, buttonHeight), label, active, hint);
            x += width + gap;
            return clicked;
        }

        if (ToolbarButton("Select", "Select blocks, drag the box's face handles to grow the selection (Q)", !placing && transform.Tool == EditTool.Select))
            transform.SetTool(EditTool.Select);
        if (ToolbarButton("Move", "Move the selection along the grid's axes (W)", !placing && transform.Tool == EditTool.Move))
            transform.SetTool(EditTool.Move);
        if (ToolbarButton("Rotate", "Turn the selection in quarter turns (E)", !placing && transform.Tool == EditTool.Rotate))
            transform.SetTool(EditTool.Rotate);
        if (ToolbarButton("Paint", "Paint where the cursor points, with a radius, previewing the colour (B)", !placing && transform.Tool == EditTool.Paint))
            transform.SetTool(EditTool.Paint);

        x += gap * 2;

        if (ToolbarButton("Undo", undo.UndoHint))
            undo.Undo();
        if (ToolbarButton("Redo", undo.RedoHint))
            undo.Redo();

        x += gap * 2;

        if (ToolbarButton("Colors", "Choose the colour and skin to build and paint with (P)"))
            Painter.OpenColorPicker();

        x += gap * 2;

        if (ToolbarButton("Frame", "Fit the grid you are editing in view (F)"))
            FrameTarget();

        // A menu's button opens and closes it, and has no tooltip while it is open
        void MenuButton(string label, string hint, Menu menu)
        {
            var text = label + "  v";
            var rect = menuButtons[menu] = new RectangleF(x, y, ui.ButtonWidth(text), buttonHeight);
            x += rect.Width + gap;
            if (ui.Button(rect, text, openMenu == menu, openMenu == menu ? null : hint))
                openMenu = openMenu == menu ? Menu.None : menu;
        }

        MenuButton("View", "Standard views and the camera's up direction", Menu.View);
        MenuButton("Scene", "Backdrop, light direction and ambient light", Menu.Scene);
        MenuButton(symmetryMenu.Label, "Mirror mode and the mirror planes of the grid you are editing", Menu.Symmetry);

        const string closeLabel = "Close";
        var closeWidth = ui.ButtonWidth(closeLabel);
        var closeRect = new RectangleF(bar.Right - closeWidth - ui.Px(14), y, closeWidth, buttonHeight);
        if (ui.Button(closeRect, closeLabel, hint: "Leave the editor (Esc)"))
            RequestClose();
    }

    private static int Now => Sandbox.MySandboxGame.TotalGamePlayTimeInMilliseconds;

    private void DrawMenus()
    {
        if (openMenu == Menu.None)
            return;

        var layout = openMenu switch
        {
            Menu.View => new MenuLayout(280, 7 + 1 + 2, DrawViewMenu),
            Menu.Scene => new MenuLayout(340, 1 + 1 + 1 + 4 + 1 + 1 + 1, DrawSceneMenu),
            _ => new MenuLayout(420, symmetryMenu.Rows, symmetryMenu.Draw),
        };

        var anchor = menuButtons[openMenu];
        var rowHeight = ui.Px(26);
        var padding = ui.Px(8);
        var height = 2 * padding + layout.Rows * rowHeight + ui.Px(16);
        var rect = new RectangleF(anchor.X, anchor.Bottom + ui.Px(4), ui.Px(layout.Width), height);

        // A click outside the menu and its button closes it
        var clickedOutside = MyInput.Static.IsNewLeftMousePressed() && ui.HasMouse && !rect.Contains(ui.Mouse) && !anchor.Contains(ui.Mouse);

        using (ui.Popup(rect))
        {
            var inner = new RectangleF(rect.X + padding, rect.Y + padding, rect.Width - 2 * padding, rect.Height - 2 * padding);
            layout.Draw(inner, rowHeight);
        }

        if (clickedOutside)
            openMenu = Menu.None;
    }

    private void DrawViewMenu(RectangleF area, float rowHeight)
    {
        var y = area.Y;

        void ViewItem(string label, string shortcut, ViewPreset view)
        {
            var row = new RectangleF(area.X, y, area.Width, rowHeight);
            y += rowHeight;
            if (ui.ListItem(row, label, false))
            {
                camera.SetView(view);
                openMenu = Menu.None;
            }

            ui.Label(new Vector2(row.Right - ui.Px(8), row.Center.Y), shortcut, Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        }

        ViewItem("Front", "Numpad 1", ViewPreset.Front);
        ViewItem("Back", "Ctrl + Numpad 1", ViewPreset.Back);
        ViewItem("Right", "Numpad 3", ViewPreset.Right);
        ViewItem("Left", "Ctrl + Numpad 3", ViewPreset.Left);
        ViewItem("Top", "Numpad 7", ViewPreset.Top);
        ViewItem("Bottom", "Ctrl + Numpad 7", ViewPreset.Bottom);
        ViewItem("Isometric", "Numpad 5", ViewPreset.Isometric);

        // Which side of the grid is up for the orbit camera
        y += ui.Px(8);
        ui.Label(new Vector2(area.X, y + rowHeight / 2), "Up direction (grid)", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        y += rowHeight;

        var choices = new[] { CameraUp.Up, CameraUp.Forward, CameraUp.Right, CameraUp.Down, CameraUp.Backward, CameraUp.Left };
        var gap = ui.Px(4);
        var buttonWidth = (area.Width - 2 * gap) / 3;
        for (var i = 0; i < choices.Length; i++)
        {
            var choice = choices[i];
            var button = new RectangleF(area.X + (i % 3) * (buttonWidth + gap), y + (i / 3) * (rowHeight + gap), buttonWidth, rowHeight);
            if (ui.Button(button, choice.ToString(), camera.UpAxis == choice, $"Orbit with the grid's {choice.ToString().ToLowerInvariant()} side up"))
            {
                camera.SetUp(choice);
                Config.Current.CameraUp = choice;
            }
        }
    }

    private void DrawSceneMenu(RectangleF area, float rowHeight)
    {
        var config = Config.Current;
        var y = area.Y;
        var gap = ui.Px(4);

        RectangleF Row()
        {
            var row = new RectangleF(area.X, y, area.Width, rowHeight);
            y += rowHeight;
            return row;
        }

        // Backdrop
        var backgroundRow = Row();
        ui.Label(new Vector2(backgroundRow.X, backgroundRow.Center.Y), "Backdrop", Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        var choices = new[] { SceneBackground.World, SceneBackground.Grey, SceneBackground.White };
        var labelWidth = ui.Px(90);
        var buttonWidth = (backgroundRow.Width - labelWidth - 2 * gap) / choices.Length;
        for (var i = 0; i < choices.Length; i++)
        {
            var button = new RectangleF(backgroundRow.X + labelWidth + i * (buttonWidth + gap), backgroundRow.Y + ui.Px(1), buttonWidth, rowHeight - ui.Px(2));
            var hint = choices[i] == SceneBackground.World ? "The world's sky" : $"A plain {choices[i].ToString().ToLowerInvariant()} backdrop";
            if (ui.Button(button, choices[i] == SceneBackground.World ? "Sky" : choices[i].ToString(), config.Background == choices[i], hint))
                config.Background = choices[i];
        }

        y += ui.Px(8);

        // Light
        config.CustomLight = ui.Checkbox(Row(), "Custom light direction", config.CustomLight, "Light the ship from a direction of your choice instead of the sun");
        if (config.CustomLight)
        {
            config.LightAzimuth = (float)Math.Round(ui.Slider("scene.azimuth", Row(), "Around", config.LightAzimuth, -180f, 180f, "0'°'",
                "Angle around the up axis the light comes from"));
            config.LightElevation = (float)Math.Round(ui.Slider("scene.elevation", Row(), "Height", config.LightElevation, -90f, 90f, "0'°'",
                "Angle of the light above the horizon"));
            var follows = ui.Checkbox(Row(), "Follows the camera", config.LightFollowsCamera,
                "Keep the light at the same angle to the camera while orbiting (0° is from behind the camera)");
            if (follows != config.LightFollowsCamera)
            {
                // Keep the light where it is: Around is measured from the camera when following, from the grid otherwise
                var yaw = MathHelper.ToDegrees((float)camera.Yaw);
                var azimuth = config.LightAzimuth + (follows ? -yaw : yaw);
                config.LightAzimuth = (float)Math.Round(MathHelper.WrapAngle(MathHelper.ToRadians(azimuth)) * 180f / Math.PI);
                config.LightFollowsCamera = follows;
            }
        }
        else
        {
            ui.Label(new Vector2(area.X, y + rowHeight / 2), "Lit by the world's sun", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            y += 3 * rowHeight;
        }

        y += ui.Px(8);

        // Ambient
        config.AmbientIntensity = (float)Math.Round(ui.Slider("scene.ambient", Row(), "Ambient", config.AmbientIntensity, 0f, 4f, "0.0",
            "Strength of the ambient (indirect) light, 1 is the game's"), 1);

        y += ui.Px(4);
        var reset = new RectangleF(area.X, y, ui.ButtonWidth("Reset"), rowHeight);
        if (ui.Button(reset, "Reset", hint: "Back to the world's sky, sun and ambient light"))
        {
            config.Background = Config.Default.Background;
            config.CustomLight = Config.Default.CustomLight;
            config.LightAzimuth = Config.Default.LightAzimuth;
            config.LightElevation = Config.Default.LightElevation;
            config.LightFollowsCamera = Config.Default.LightFollowsCamera;
            config.AmbientIntensity = Config.Default.AmbientIntensity;
        }
    }

    /// <summary>
    /// While Ctrl + wheel steps through variants: the whole variant group as a grid of icons above the active toolbar
    /// slot, with the block in hand highlighted. A variant can be clicked to take it. Shown from the first wheel step
    /// until a few seconds after the last one (kept open while the cursor is over it), and hidden as soon as Ctrl is
    /// released.
    /// </summary>
    private void DrawVariantPane(MyCubeBlockDefinition current)
    {
        if (!MyInput.Static.IsAnyCtrlKeyPressed())
            variantPaneUntil = 0;

        if (current == null || Now >= variantPaneUntil)
            return;

        var variants = BuilderBlocks.GetVariants();
        var index = variants.IndexOf(current);
        if (variants.Count < 2 || index < 0)
            return;

        // Grows sideways up to 5 tiles, then adds rows. Very large groups show a window of rows around the block in hand.
        const int maxColumns = 5;
        const int maxRows = 8;
        var columns = Math.Min(variants.Count, maxColumns);
        var totalRows = (variants.Count + columns - 1) / columns;
        var rows = Math.Min(totalRows, maxRows);
        var firstRow = MathHelper.Clamp(index / columns - rows / 2, 0, totalRows - rows);

        var padding = ui.Px(6);
        var gap = ui.Px(4);
        var tile = ui.Px(56);
        var width = 2 * padding + columns * tile + (columns - 1) * gap;
        var height = 2 * padding + rows * tile + (rows - 1) * gap;
        var centerX = toolbar.ActiveSlotRect?.Center.X ?? toolbar.Area.Center.X;
        var x = MathHelper.Clamp(centerX - width / 2, ui.Screen.X + padding, ui.Screen.Right - width - padding);
        var pane = new RectangleF(x, toolbar.Area.Y - ui.Px(48) - height, width, height);

        ui.Panel(pane);
        ui.Outline(pane, Theme.Border);
        if (ui.IsHovered(pane))
            variantPaneUntil = Math.Max(variantPaneUntil, Now + VariantPaneMilliseconds);

        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var i = (firstRow + row) * columns + column;
                if (i >= variants.Count)
                    break;

                var variant = variants[i];
                var rect = new RectangleF(pane.X + padding + column * (tile + gap), pane.Y + padding + row * (tile + gap), tile, tile);
                var icon = MyStringId.GetOrCompute(variant.Id.ToString());
                if (ui.IconButton(rect, icon, i == index, variant.DisplayNameText) && i != index)
                    BuilderBlocks.SetVariant(variant);
            }
        }

        // More variants above or below the visible rows
        if (firstRow > 0)
            ui.Label(new Vector2(pane.Right - padding, pane.Y), "...", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_BOTTOM);
        if (firstRow + rows < totalRows)
            ui.Label(new Vector2(pane.Right - padding, pane.Bottom), "...", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP);
    }

    public void ShowMessage(string text, Color color, int milliseconds = 2500)
    {
        message = text;
        messageColor = color;
        messageUntil = Now + milliseconds;
    }

    /// <summary>A short message centred above the toolbar, fading out at the end.</summary>
    private void DrawMessage(float bottom)
    {
        var remaining = messageUntil - Now;
        if (message == null || remaining <= 0)
            return;

        var alpha = Math.Min(1f, remaining / 500f);
        var size = ui.MeasureText(message) + new Vector2(ui.Px(24), ui.Px(10));
        var rect = new RectangleF(ui.Screen.Center.X - size.X / 2, bottom - size.Y, size.X, size.Y);
        ui.Fill(rect, Theme.Tooltip * alpha);
        ui.Label(rect.Center, message, messageColor * alpha, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
    }

    private void DrawStatusBar(bool placing)
    {
        var height = StatusBarHeight;
        var bar = new RectangleF(ui.Screen.X, ui.Screen.Bottom - height, ui.Screen.Width, height);

        // The toolbar sits on top of the middle of the bar, the bar is split around it
        var padding = ui.Px(14);
        var toolbarArea = toolbar.Area;
        var hasToolbar = toolbarArea.Width > 0;
        if (hasToolbar)
        {
            var gap = ui.Px(8);
            ui.Panel(new RectangleF(bar.X, bar.Y, Math.Max(0, toolbarArea.X - gap - bar.X), bar.Height));
            ui.Panel(new RectangleF(toolbarArea.Right + gap, bar.Y, Math.Max(0, bar.Right - toolbarArea.Right - gap), bar.Height));
        }
        else
        {
            ui.Panel(bar);
        }

        var leftWidth = (hasToolbar ? toolbarArea.X : bar.Right) - bar.X - 2 * padding;
        var rightWidth = bar.Right - (hasToolbar ? toolbarArea.Right : bar.X) - 2 * padding;

        var hints = CopyPaste.IsPasting
            ? "LMB: paste   PgUp-Del: rotate   Ctrl + wheel: closer / further   Esc: stop pasting"
            : placing
            ? "LMB: place   RMB: remove   Ctrl + drag: line   Ctrl + Shift + drag: plane   Ctrl + wheel: variant   PgUp-Del: rotate   Esc: stop"
            : paint.InUse ? paint.Hints : transform.Hints;
        ui.Label(new Vector2(bar.Right - padding, bar.Center.Y), hints, Theme.TextDim,
            MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER, Math.Max(0, rightWidth));

        var info = CopyPaste.IsPasting ? "Pasting" : placing ? $"Placing: {Builder.CurrentBlockDefinition?.DisplayNameText}" : paint.Status ?? transform.Status ?? picker.Describe()
            ?? (focus.Grid != null ? $"Editing: {focus.Grid.DisplayName}" : "No grid in view");
        ui.Label(new Vector2(bar.X + padding, bar.Center.Y), info, Theme.Text,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, Math.Max(0, leftWidth));
    }

    #endregion

    #region Building

    private static MyCubeBuilder Builder => MyCubeBuilder.Static;

    #endregion

    #region Targeting

    private void FrameTarget()
    {
        var target = focus.Grid;
        if (target == null)
            return;

        camera.SetFrame(target.WorldMatrix);
        camera.FrameBox(target.PositionComp.WorldAABB, VerticalFov);
    }

    /// <summary>Makes the grid the one being edited and centres the camera on it. Its blocks stay selected one by one.</summary>
    private void Focus(MyCubeGrid grid)
    {
        if (grid == null || grid.MarkedForClose)
            return;

        if (grid != focus.Grid)
            ShowMessage($"Editing {grid.DisplayName}", Theme.Accent);
        focus.Set(grid);
        FrameTarget();
    }

    /// <summary>A grid picked in the panel: the focus is framed, other grids are selected as a whole (Shift adds, Ctrl toggles).</summary>
    private void PickGrid(MyCubeGrid grid)
    {
        if (grid == focus.Grid)
            FrameTarget();
        else
            selection.Apply(grid.GetBlocks().ToList(), Selection.ModeFromKeys(MyInput.Static));
    }

    #endregion

    private static readonly HarmonyLib.AccessTools.FieldRef<MyThirdPersonSpectator, bool> ThirdPersonSaveSettingsPending =
        HarmonyLib.AccessTools.FieldRefAccess<MyThirdPersonSpectator, bool>("m_saveSettings");

    private static float VerticalFov => MySector.MainCamera?.FieldOfView ?? MathHelper.ToRadians(70);

    private static float ViewportHeight => MySector.MainCamera?.Viewport.Height ?? 1080f;
}
