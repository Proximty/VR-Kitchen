using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// Handles filling a fry basket when it touches a fry station trigger
/// and updating its visuals when the fries are cooked.
/// </summary>
public class FryBasket : MonoBehaviour
{
    [Header("Tags")]
    [Tooltip("Tag on the fry station trigger collider that fills this basket.")]
    [SerializeField] private string fryStationTag = "FryStation";

    [Header("Fries Visuals")]
    [Tooltip("Child GameObject showing raw fries inside the basket (disabled at start).")]
    [SerializeField] private GameObject rawFriesVisual;
    [Tooltip("Optional child GameObject showing cooked fries. If left empty, rawFriesVisual stays active.")]
    [SerializeField] private GameObject cookedFriesVisual;

    [Header("Audio (Optional)")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip fillSound;

    [Header("Events")]
    public UnityEvent onBasketFilled;
    public UnityEvent onFriesCooked;
    public UnityEvent onBasketEmptied;

    public bool IsFilled { get; private set; }
    public bool IsCooked { get; private set; }

    private void Awake()
    {
        UpdateVisuals();
    }

    private void OnTriggerEnter(Collider other)
    {
        if (IsFilled) return;

        if (other.CompareTag(fryStationTag))
        {
            FillWithFries();
        }
    }

    /// <summary>
    /// Fills the basket with raw fries.
    /// </summary>
    public void FillWithFries()
    {
        if (IsFilled) return;

        IsFilled = true;
        IsCooked = false;
        UpdateVisuals();

        if (audioSource != null && fillSound != null)
        {
            audioSource.PlayOneShot(fillSound);
        }

        onBasketFilled?.Invoke();
    }

    /// <summary>
    /// Marks the fries currently in the basket as cooked.
    /// </summary>
    public void MarkCooked()
    {
        if (!IsFilled || IsCooked) return;

        IsCooked = true;
        UpdateVisuals();
        onFriesCooked?.Invoke();
    }

    /// <summary>
    /// Empties the basket so it can be filled again.
    /// </summary>
    public void EmptyBasket()
    {
        IsFilled = false;
        IsCooked = false;
        UpdateVisuals();
        onBasketEmptied?.Invoke();
    }

    private void UpdateVisuals()
    {
        bool showCooked = IsFilled && IsCooked && cookedFriesVisual != null;
        bool showRaw = IsFilled && !showCooked;

        if (rawFriesVisual != null)
        {
            rawFriesVisual.SetActive(showRaw);
        }

        if (cookedFriesVisual != null)
        {
            cookedFriesVisual.SetActive(showCooked);
        }
    }
}
