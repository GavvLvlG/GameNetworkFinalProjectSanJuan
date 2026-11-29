using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

/// <summary>
/// Lets the player drag a wire endpoint to its matching endpoint in the wiring minigame.
/// </summary>
public class WireTask : MonoBehaviour
{
    [Header("References")]
    public SpriteRenderer wireEnd;
    public GameObject lightOn;
    [SerializeField] private Camera taskCamera;

    [Header("Interaction")]
    [SerializeField, Min(0f)] private float dragHitPadding = 0.2f;
    [SerializeField, Min(0f)] private float connectionRadius = 0.35f;

    private Transform wireInTransform;
    private SpriteRenderer wireInRenderer;
    private Collider2D wireCollider;
    private Vector3 startPoint;
    private Vector3 startPosition;
    private Quaternion startRotation;
    private Vector3 wireEndStartLocalPosition;
    private Vector3 wireInStartLocalPosition;
    private Vector2 wireEndStartSize;
    private float copperLength;
    private float localRightSign;
    private bool isDragging;
    private bool isConnected;

    private void Start()
    {
        if (transform.parent == null || wireEnd == null)
        {
            Debug.LogError($"{nameof(WireTask)} requires a parent transform and a Wire_end SpriteRenderer.", this);
            enabled = false;
            return;
        }

        wireCollider = GetComponent<Collider2D>();
        wireInTransform = wireEnd.transform.parent.Find("Wire_in");
        wireInRenderer = wireInTransform != null ? wireInTransform.GetComponent<SpriteRenderer>() : null;
        if (wireCollider == null || wireInTransform == null || wireInRenderer == null || wireInRenderer.sprite == null)
        {
            Debug.LogError($"{nameof(WireTask)} requires a Collider2D and a valid Wire_in SpriteRenderer.", this);
            enabled = false;
            return;
        }

        taskCamera = ResolveTaskCamera();
        startPoint = transform.parent.position;
        startPosition = transform.position;
        startRotation = transform.rotation;
        localRightSign = transform.lossyScale.x < 0f ? -1f : 1f;
        copperLength = wireInRenderer.sprite.bounds.size.x;
        wireEndStartLocalPosition = wireEnd.transform.localPosition;
        wireInStartLocalPosition = wireInTransform.localPosition;
        wireEndStartSize = wireEnd.size;
    }

    private void Update()
    {
        Mouse mouse = Mouse.current;
        if (mouse == null || isConnected)
            return;

        if (taskCamera == null || !taskCamera.isActiveAndEnabled)
            taskCamera = ResolveTaskCamera();

        if (taskCamera == null || !TryGetPointerWorldPosition(mouse, out Vector3 pointerPosition))
            return;

        if (!isDragging && mouse.leftButton.wasPressedThisFrame && IsPointerOverWire(pointerPosition))
            isDragging = true;

        if (isDragging && mouse.leftButton.isPressed)
            DragWire(pointerPosition);

        if (isDragging && mouse.leftButton.wasReleasedThisFrame)
        {
            isDragging = false;
            if (!isConnected)
                RetractWire();
        }
    }

    private Camera ResolveTaskCamera()
    {
        Camera[] cameras = Camera.allCameras;
        foreach (Camera candidate in cameras)
        {
            if (candidate != null && candidate.isActiveAndEnabled && candidate.gameObject.scene == gameObject.scene)
                return candidate;
        }

        return null;
    }

    private bool TryGetPointerWorldPosition(Mouse mouse, out Vector3 pointerPosition)
    {
        Ray pointerRay = taskCamera.ScreenPointToRay(mouse.position.ReadValue());
        Plane wirePlane = new Plane(transform.forward, transform.position);
        if (wirePlane.Raycast(pointerRay, out float distance))
        {
            pointerPosition = pointerRay.GetPoint(distance);
            return true;
        }

        pointerPosition = Vector3.zero;
        return false;
    }

    private bool IsPointerOverWire(Vector3 pointerPosition)
    {
        Bounds bounds = wireCollider.bounds;
        return Mathf.Abs(pointerPosition.x - bounds.center.x) <= bounds.extents.x + dragHitPadding &&
               Mathf.Abs(pointerPosition.y - bounds.center.y) <= bounds.extents.y + dragHitPadding;
    }

    private void DragWire(Vector3 pointerPosition)
    {
        Collider2D[] colliders = Physics2D.OverlapCircleAll(pointerPosition, connectionRadius);
        foreach (Collider2D collider in colliders)
        {
            if (collider == wireCollider)
                continue;

            WireTask targetWire = collider.GetComponent<WireTask>();
            if (targetWire == null || targetWire == this || targetWire.isConnected || !AreMatchingWires(targetWire))
                continue;

            Vector3 targetPosition = collider.bounds.center;
            UpdateWire(targetPosition);
            if (SwitchCount.instance != null)
                SwitchCount.instance.SwitchChange(1);

            targetWire.CompleteConnection();
            CompleteConnection();
            return;
        }

        UpdateWire(pointerPosition);
    }

    private bool AreMatchingWires(WireTask targetWire)
    {
        Transform thisWireRoot = transform.parent;
        Transform targetWireRoot = targetWire.transform.parent;
        return thisWireRoot != null && targetWireRoot != null &&
               string.Equals(thisWireRoot.name, targetWireRoot.name, System.StringComparison.Ordinal);
    }

    private void UpdateWire(Vector3 endpoint)
    {
        Vector3 direction = endpoint - startPoint;
        float distance = direction.magnitude;
        if (distance <= 0.001f)
            return;

        direction /= distance;
        transform.position = endpoint;
        transform.right = direction * localRightSign;

        float bodyLength = Mathf.Max(wireEndStartSize.x, distance - copperLength);
        Vector3 endLocalPosition = wireEndStartLocalPosition;
        endLocalPosition.x = -(distance + copperLength) * 0.5f;
        wireEnd.transform.localPosition = endLocalPosition;
        wireEnd.size = new Vector2(bodyLength, wireEndStartSize.y);

        Vector3 copperLocalPosition = wireInStartLocalPosition;
        copperLocalPosition.x = -copperLength * 0.5f;
        wireInTransform.localPosition = copperLocalPosition;
    }

    private void RetractWire()
    {
        transform.position = startPosition;
        transform.rotation = startRotation;
        wireEnd.transform.localPosition = wireEndStartLocalPosition;
        wireEnd.size = wireEndStartSize;
        wireInTransform.localPosition = wireInStartLocalPosition;
    }

    private void CompleteConnection()
    {
        if (isConnected)
            return;

        isConnected = true;
        if (lightOn != null)
            lightOn.SetActive(true);

        wireCollider.enabled = false;
        Destroy(this);
    }
}
