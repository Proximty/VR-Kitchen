using UnityEngine;

public class IngredientDataChecker : MonoBehaviour
{
    [SerializeField] public IngredientData ingredientData;
    [SerializeField] private Material cookedMaterial;
    [SerializeField] private Material burnedMaterial;

    private void Awake()
    {
        // Maak per instantie een eigen kopie zodat bakken op 1 burger niet alle andere burgers verandert
        if (ingredientData != null)
        {
            ingredientData = Instantiate(ingredientData);
        }
    }

    public void IncreaseEdibleValue()
    {
        ingredientData.edible += Time.deltaTime * 20;
        Debug.Log(ingredientData.edible);
        if (cookedMaterial != null && ingredientData.edible >= 100 && ingredientData.edible <= 200)
        {
            GetComponent<Renderer>().material = cookedMaterial;
        }
        else if (burnedMaterial != null && ingredientData.edible >= 200)
        {
            GetComponent<Renderer>().material = burnedMaterial;
        }
    }
}
