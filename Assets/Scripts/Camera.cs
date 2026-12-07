using UnityEngine;
using UnityEngine.EventSystems;

#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Camera controller providing editor-like navigation in play mode:
/// - Scroll wheel: Zoom in / zoom out
/// - WASD or Arrow keys: Move left, right, forward, backward
/// - Space / E / PageUp: Move up; Q / C / PageDown: Move down
/// - On-screen buttons (UINavControls) call ZoomBy / MoveVertical for the same moves
/// - Right-click + drag: Look around / rotate camera
/// - Middle-click + drag: Pan camera
/// - Left Shift: Fast movement (boost)
/// - Left Ctrl: Slow / precision movement
/// - 2D plan view (SetPlanView, the "Xem 2D" toolbar button): top-down orthographic, North up; scroll zooms at the
///   cursor, WASD / right- or middle-drag move the plan, E / Q zoom out / in
/// </summary>
[AddComponentMenu("Camera/Editor Camera Controller")]
public class Camera : MonoBehaviour
{
    [Header("Movement")]
    [Tooltip("Base movement speed in units per second.")]
    [SerializeField] private float moveSpeed = 15f;

    [Tooltip("Speed multiplier applied when holding Shift.")]
    [SerializeField] private float fastMoveMultiplier = 2.5f;

    [Tooltip("Speed multiplier applied when holding Ctrl.")]
    [SerializeField] private float slowMoveMultiplier = 0.3f;

    [Tooltip("If true, WASD/Arrow keys move parallel to the ground (XZ plane). If false, moves in full 3D direction of camera view.")]
    [SerializeField] private bool moveParallelToGround = false;

    [Header("Zoom")]
    [Tooltip("Zoom speed when using the scroll wheel.")]
    [SerializeField] private float zoomSpeed = 20f;

    [Header("Rotation (Mouse Drag)")]
    [Tooltip("Sensitivity of mouse rotation.")]
    [SerializeField] private float lookSensitivity = 0.15f;

    [Tooltip("Allow holding and dragging Left Mouse Button to look around as well (disabled by default so Left Click can click UI and drag models).")]
    [SerializeField] private bool allowLeftClickLook = false;

    [Tooltip("Invert vertical look direction.")]
    [SerializeField] private bool invertY = false;

    [Tooltip("Minimum vertical angle (degrees).")]
    [SerializeField] private float minPitch = -89f;

    [Tooltip("Maximum vertical angle (degrees).")]
    [SerializeField] private float maxPitch = 89f;

    [Tooltip("Lock and hide cursor while holding Mouse Button to look around.")]
    [SerializeField] private bool lockCursorOnLook = true;

    [Header("Pan (Middle-Click Drag)")]
    [Tooltip("Pan speed when dragging with the middle mouse button.")]
    [SerializeField] private float panSpeed = 10f;

    [Header("Smoothing")]
    [Tooltip("Enable smooth interpolation for movement and rotation.")]
    [SerializeField] private bool smoothMovement = true;

    [Tooltip("Smooth factor (higher is sharper, lower is softer).")]
    [SerializeField] private float smoothFactor = 15f;

    [Header("2D plan view")]
    [Tooltip("Height (m) above the ground of the top-down camera in the 2D view.")]
    [SerializeField] private float planHeight = 300f;
    [SerializeField] private float minPlanSize = 3f;
    [SerializeField] private float maxPlanSize = 400f;

    private Vector3 targetPosition;
    private float targetYaw;
    private float targetPitch;
    private bool isLooking;

    // 2D plan view: orthographic, looking straight down with North (+Z) up
    private bool planView;
    private float targetPlanSize;
    private bool isPanning;
    private UnityEngine.Camera cam;
    private Vector3 saved3DPosition;
    private float savedYaw;
    private float savedPitch;
    private bool savedOrthographic;
    private float savedOrthoSize;
    private float savedNear;
    private float savedFar;

    /// <summary>
    /// True while the camera shows the 2D plan (top-down, orthographic).
    /// </summary>
    public bool IsPlanView => planView;

    private void OnEnable()
    {
        targetPosition = transform.position;
        Vector3 euler = transform.eulerAngles;
        targetYaw = euler.y;
        targetPitch = euler.x;
        if (targetPitch > 180f)
            targetPitch -= 360f;
    }

    private void OnDisable()
    {
        ReleaseCursor();
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        if (!hasFocus)
        {
            ReleaseCursor();
        }
    }

    private void Update()
    {
        if (planView)
        {
            HandlePlanZoom();
            HandlePlanMovement();
            HandlePlanPan();
            ApplyTransform();
            ApplyPlanSize();
            return;
        }

        HandleRotation();
        HandleZoom();
        HandleMovement();
        HandlePan();
        ApplyTransform();
    }

    private void HandleRotation()
    {
        // Don't capture rotation or lock cursor if interacting with UI buttons
        if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject())
        {
            if (isLooking) ReleaseCursor();
            return;
        }

        // Don't rotate camera if currently dragging a 3D model
        if (ModelMovement.Instance != null && ModelMovement.Instance.IsDragging)
        {
            if (isLooking) ReleaseCursor();
            return;
        }

        // While splitting a land edge, the right-click picks the split point instead (see LandBoundaryEditor)
        if (LandBoundaryEditor.Instance != null && LandBoundaryEditor.Instance.IsWaitingForSplit)
        {
            if (isLooking) ReleaseCursor();
            return;
        }

#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse == null) return;

        bool isLookPressed = mouse.rightButton.isPressed || (allowLeftClickLook && mouse.leftButton.isPressed);
        bool lookStarted = mouse.rightButton.wasPressedThisFrame || (allowLeftClickLook && mouse.leftButton.wasPressedThisFrame);

        if (lookStarted)
        {
            isLooking = true;
            if (lockCursorOnLook)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
        }
        else if (!isLookPressed && isLooking)
        {
            ReleaseCursor();
        }

        if (isLooking && isLookPressed)
        {
            Vector2 delta = mouse.delta.ReadValue();
            targetYaw += delta.x * lookSensitivity;
            targetPitch += (invertY ? delta.y : -delta.y) * lookSensitivity;
            targetPitch = Mathf.Clamp(targetPitch, minPitch, maxPitch);
        }
#else
        bool isLookPressed = Input.GetMouseButton(1) || (allowLeftClickLook && Input.GetMouseButton(0));
        bool lookStarted = Input.GetMouseButtonDown(1) || (allowLeftClickLook && Input.GetMouseButtonDown(0));

        if (lookStarted)
        {
            isLooking = true;
            if (lockCursorOnLook)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
        }
        else if (!isLookPressed && isLooking)
        {
            ReleaseCursor();
        }

        if (isLooking && isLookPressed)
        {
            float deltaX = Input.GetAxis("Mouse X");
            float deltaY = Input.GetAxis("Mouse Y");
            targetYaw += deltaX * lookSensitivity * 10f;
            targetPitch += (invertY ? deltaY : -deltaY) * lookSensitivity * 10f;
            targetPitch = Mathf.Clamp(targetPitch, minPitch, maxPitch);
        }
#endif
    }

    private void HandleZoom()
    {
        // Let the scroll wheel scroll UI panels instead of zooming when hovering over them
        if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject())
        {
            return;
        }

        float scrollInput = 0f;

#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            float rawScroll = mouse.scroll.ReadValue().y;
            if (Mathf.Abs(rawScroll) > 0.01f)
            {
                // Standard mouse wheels output ~120 per notch
                scrollInput = (Mathf.Abs(rawScroll) >= 120f) ? (rawScroll / 120f) : Mathf.Sign(rawScroll);
            }
        }
#else
        scrollInput = Input.GetAxis("Mouse ScrollWheel") * 10f;
#endif

        if (Mathf.Abs(scrollInput) > 0.001f)
        {
            float speedMultiplier = 1f;

#if ENABLE_INPUT_SYSTEM
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && (keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed))
                speedMultiplier = fastMoveMultiplier;
#else
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                speedMultiplier = fastMoveMultiplier;
#endif

            targetPosition += transform.forward * (scrollInput * zoomSpeed * speedMultiplier * 0.1f);
        }
    }

    private void HandleMovement()
    {
        // Typing a number into a UI field (e.g. the land panel) must not fly the camera around
        if (UIBuild.IsTyping()) return;

        bool moveForward = false;
        bool moveBackward = false;
        bool moveLeft = false;
        bool moveRight = false;
        bool moveUp = false;
        bool moveDown = false;
        bool isFast = false;
        bool isSlow = false;

#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            moveForward = keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed;
            moveBackward = keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed;
            moveLeft = keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed;
            moveRight = keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed;
            moveUp = keyboard.eKey.isPressed || keyboard.spaceKey.isPressed || keyboard.pageUpKey.isPressed;
            moveDown = keyboard.qKey.isPressed || keyboard.cKey.isPressed || keyboard.pageDownKey.isPressed;

            isFast = keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed;
            isSlow = keyboard.leftCtrlKey.isPressed || keyboard.rightCtrlKey.isPressed;
        }
#else
        moveForward = Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow);
        moveBackward = Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow);
        moveLeft = Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow);
        moveRight = Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow);
        moveUp = Input.GetKey(KeyCode.E) || Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.PageUp);
        moveDown = Input.GetKey(KeyCode.Q) || Input.GetKey(KeyCode.C) || Input.GetKey(KeyCode.PageDown);

        isFast = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        isSlow = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
#endif

        Vector3 moveDir = Vector3.zero;

        Vector3 forwardVec = moveParallelToGround
            ? Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized
            : transform.forward;

        Vector3 rightVec = moveParallelToGround
            ? Vector3.ProjectOnPlane(transform.right, Vector3.up).normalized
            : transform.right;

        if (forwardVec.sqrMagnitude < 0.0001f) forwardVec = transform.forward;
        if (rightVec.sqrMagnitude < 0.0001f) rightVec = transform.right;

        if (moveForward) moveDir += forwardVec;
        if (moveBackward) moveDir -= forwardVec;
        if (moveRight) moveDir += rightVec;
        if (moveLeft) moveDir -= rightVec;
        if (moveUp) moveDir += Vector3.up;
        if (moveDown) moveDir -= Vector3.up;

        if (moveDir.sqrMagnitude > 0.0001f)
        {
            moveDir.Normalize();

            float speed = moveSpeed;
            if (isFast) speed *= fastMoveMultiplier;
            else if (isSlow) speed *= slowMoveMultiplier;

            targetPosition += moveDir * (speed * Time.deltaTime);
        }
    }

    private void HandlePan()
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        Keyboard keyboard = Keyboard.current;
        if (mouse == null) return;

        if (mouse.middleButton.isPressed)
        {
            Vector2 delta = mouse.delta.ReadValue();
            float currentPanSpeed = panSpeed;
            if (keyboard != null && (keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed))
                currentPanSpeed *= fastMoveMultiplier;

            Vector3 panOffset = (-transform.right * delta.x - transform.up * delta.y) * (currentPanSpeed * 0.005f);
            targetPosition += panOffset;
        }
#else
        if (Input.GetMouseButton(2))
        {
            float deltaX = Input.GetAxis("Mouse X");
            float deltaY = Input.GetAxis("Mouse Y");
            float currentPanSpeed = panSpeed;
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                currentPanSpeed *= fastMoveMultiplier;

            Vector3 panOffset = (-transform.right * deltaX - transform.up * deltaY) * (currentPanSpeed * 0.1f);
            targetPosition += panOffset;
        }
#endif
    }

    private void ApplyTransform()
    {
        Quaternion targetRotation = Quaternion.Euler(targetPitch, targetYaw, 0f);

        if (smoothMovement)
        {
            float t = 1f - Mathf.Exp(-smoothFactor * Time.deltaTime);
            transform.position = Vector3.Lerp(transform.position, targetPosition, t);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRotation, t);
        }
        else
        {
            transform.position = targetPosition;
            transform.rotation = targetRotation;
        }
    }

    /// <summary>
    /// Zooms like the scroll wheel: positive notches move forward along the view direction.
    /// </summary>
    public void ZoomBy(float notches)
    {
        if (planView)
        {
            ZoomPlan(notches, null);
            return;
        }
        targetPosition += transform.forward * (notches * zoomSpeed * 0.1f);
    }

    /// <summary>
    /// Moves up (direction &gt; 0) or down (&lt; 0) at the normal movement speed for this frame.
    /// Call every frame while an up / down button is held. In the 2D view, up zooms out and down zooms in.
    /// </summary>
    public void MoveVertical(float direction)
    {
        if (planView)
        {
            ZoomPlan(-Mathf.Clamp(direction, -1f, 1f) * Time.deltaTime * 6f, null);
            return;
        }
        targetPosition += Vector3.up * (Mathf.Clamp(direction, -1f, 1f) * moveSpeed * Time.deltaTime);
    }

    /// <summary>
    /// Turns the camera smoothly to face a compass bearing (0 = North, +Z), keeping its pitch.
    /// (The 2D view always has North up.)
    /// </summary>
    public void SetYaw(float yaw)
    {
        if (planView) return;
        targetYaw += Mathf.DeltaAngle(targetYaw, yaw);
    }

    // ------------------------------------------------------------------ 2D plan view

    /// <summary>
    /// Switches between the 3D view and the 2D plan: a top-down orthographic view centred on focus that shows
    /// size metres from the middle to the top edge of the screen. Leaving the plan returns to the 3D view as it was.
    /// </summary>
    public void SetPlanView(bool on, Vector3 focus, float size)
    {
        if (on == planView) return;
        if (cam == null) cam = GetComponent<UnityEngine.Camera>();
        ReleaseCursor();
        isPanning = false;

        if (on)
        {
            saved3DPosition = targetPosition;
            savedYaw = targetYaw;
            savedPitch = targetPitch;
            planView = true;

            targetPosition = new Vector3(focus.x, focus.y + planHeight, focus.z);
            targetYaw = 0f;
            targetPitch = 90f;
            targetPlanSize = Mathf.Clamp(size, minPlanSize, maxPlanSize);
            if (cam != null)
            {
                savedOrthographic = cam.orthographic;
                savedOrthoSize = cam.orthographicSize;
                savedNear = cam.nearClipPlane;
                savedFar = cam.farClipPlane;
                cam.orthographic = true;
                cam.orthographicSize = targetPlanSize;
                cam.nearClipPlane = 1f;
                cam.farClipPlane = planHeight + 200f;
            }
        }
        else
        {
            planView = false;
            targetPosition = saved3DPosition;
            targetYaw = savedYaw;
            targetPitch = savedPitch;
            if (cam != null)
            {
                cam.orthographic = savedOrthographic;
                cam.orthographicSize = savedOrthoSize;
                cam.nearClipPlane = savedNear;
                cam.farClipPlane = savedFar;
            }
        }

        // Jump straight to the new view instead of swinging the camera across
        transform.SetPositionAndRotation(targetPosition, Quaternion.Euler(targetPitch, targetYaw, 0f));
    }

    private void HandlePlanZoom()
    {
        if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject()) return;

        float notches = 0f;
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse == null) return;
        float rawScroll = mouse.scroll.ReadValue().y;
        if (Mathf.Abs(rawScroll) > 0.01f) notches = Mathf.Abs(rawScroll) >= 120f ? rawScroll / 120f : Mathf.Sign(rawScroll);
        Vector2 pointer = mouse.position.ReadValue();
#else
        notches = Input.GetAxis("Mouse ScrollWheel") * 10f;
        Vector2 pointer = Input.mousePosition;
#endif
        if (Mathf.Abs(notches) > 0.001f) ZoomPlan(notches, pointer);
    }

    /// <summary>
    /// Zooms the plan in (notches &gt; 0) or out, keeping the ground point under the cursor (or the screen centre) still.
    /// </summary>
    private void ZoomPlan(float notches, Vector2? pointer)
    {
        float oldSize = targetPlanSize;
        float newSize = Mathf.Clamp(oldSize * Mathf.Pow(0.88f, notches), minPlanSize, maxPlanSize);
        targetPlanSize = newSize;

        if (pointer.HasValue && Screen.height > 0)
        {
            // Screen right = +X, screen up = +Z in the plan
            Vector2 fromCentre = pointer.Value - new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            float worldPerPixelChange = 2f * (oldSize - newSize) / Screen.height;
            targetPosition += new Vector3(fromCentre.x, 0f, fromCentre.y) * worldPerPixelChange;
        }
    }

    private void HandlePlanMovement()
    {
        if (UIBuild.IsTyping()) return;

        Vector2 dir = Vector2.zero;
        bool fast = false;
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null) return;
        if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed) dir.y += 1f;
        if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed) dir.y -= 1f;
        if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed) dir.x += 1f;
        if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed) dir.x -= 1f;
        fast = keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed;
        bool zoomIn = keyboard.qKey.isPressed || keyboard.cKey.isPressed || keyboard.pageDownKey.isPressed;
        bool zoomOut = keyboard.eKey.isPressed || keyboard.spaceKey.isPressed || keyboard.pageUpKey.isPressed;
#else
        if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) dir.y += 1f;
        if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) dir.y -= 1f;
        if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) dir.x += 1f;
        if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) dir.x -= 1f;
        fast = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        bool zoomIn = Input.GetKey(KeyCode.Q) || Input.GetKey(KeyCode.C) || Input.GetKey(KeyCode.PageDown);
        bool zoomOut = Input.GetKey(KeyCode.E) || Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.PageUp);
#endif
        if (zoomIn != zoomOut) MoveVertical(zoomOut ? 1f : -1f);
        if (dir.sqrMagnitude < 0.0001f) return;

        // Pan about one screen height every ~1.5 s, whatever the zoom
        float speed = targetPlanSize * 1.3f * (fast ? fastMoveMultiplier : 1f);
        dir.Normalize();
        targetPosition += new Vector3(dir.x, 0f, dir.y) * (speed * Time.deltaTime);
    }

    /// <summary>
    /// Middle- or right-drag moves the plan with the cursor (no looking around in 2D).
    /// </summary>
    private void HandlePlanPan()
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse == null) return;
        bool pressed = mouse.middleButton.isPressed || mouse.rightButton.isPressed;
        bool started = mouse.middleButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame;
        Vector2 delta = mouse.delta.ReadValue();
#else
        bool pressed = Input.GetMouseButton(2) || Input.GetMouseButton(1);
        bool started = Input.GetMouseButtonDown(2) || Input.GetMouseButtonDown(1);
        Vector2 delta = new Vector2(Input.GetAxis("Mouse X"), Input.GetAxis("Mouse Y")) * 20f;
#endif
        bool blocked = (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject()) ||
                       (ModelMovement.Instance != null && ModelMovement.Instance.IsDragging) ||
                       (LandBoundaryEditor.Instance != null && LandBoundaryEditor.Instance.IsWaitingForSplit);
        if (started) isPanning = !blocked;
        if (!pressed) isPanning = false;
        if (!isPanning || Screen.height <= 0) return;

        float worldPerPixel = 2f * targetPlanSize / Screen.height;
        targetPosition -= new Vector3(delta.x, 0f, delta.y) * worldPerPixel;
    }

    private void ApplyPlanSize()
    {
        if (cam == null) return;
        cam.orthographicSize = smoothMovement
            ? Mathf.Lerp(cam.orthographicSize, targetPlanSize, 1f - Mathf.Exp(-smoothFactor * Time.deltaTime))
            : targetPlanSize;
    }

    private void ReleaseCursor()
    {
        isLooking = false;
        if (lockCursorOnLook)
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
    }
}
