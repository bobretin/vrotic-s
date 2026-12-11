using UnityEngine;

public enum DrinkType
{
    Red,
    Green
}

public class DrinkItem : MonoBehaviour
{
    [SerializeField] private DrinkType drinkType;

    public DrinkType Type => drinkType;
}