using UnityEngine;

public class ServeZone : MonoBehaviour
{
    [SerializeField] private NPCCustomer currentNPC;

    public void SetCurrentNPC(NPCCustomer npc)
    {
        currentNPC = npc;
    }

    private void OnTriggerEnter(Collider other)
    {
        if (currentNPC == null || !currentNPC.CanAcceptDrink)
            return;

        DrinkItem drink = other.GetComponentInParent<DrinkItem>();
        if (drink == null)
            return;

        currentNPC.ServeDrink(drink.Type);
        Destroy(drink.gameObject);
    }
}