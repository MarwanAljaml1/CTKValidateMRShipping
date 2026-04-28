using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Linq;


namespace CTKValidateMRShipping
{
    public class Validate : IPlugin
    {
        private const string EntityName = "ctkyelo_materialrequestlinedelivery";

        // Material Request Line Delivery fields
        private const string ProductField = "ctkyelo_product";
        private const string FromWarehouseField = "ctkyelo_fromwarehouse";
        private const string ShippedQtyField = "ctkyelo_requestedquantity"; // Shipped Quantity

        // Product Inventory table/fields
        private const string ProductInventoryEntity = "msdyn_productinventory";
        private const string InventoryProductField = "msdyn_product";
        private const string InventoryWarehouseField = "msdyn_warehouse";

        // Different environments may use one of these
        private const string QtyOnHandField1 = "msdyn_qtyonhand";

        public void Execute(IServiceProvider serviceProvider)
        {
            ITracingService tracingService =
                (ITracingService)serviceProvider.GetService(typeof(ITracingService));

            IPluginExecutionContext context =
                (IPluginExecutionContext)serviceProvider.GetService(typeof(IPluginExecutionContext));

            IOrganizationServiceFactory serviceFactory =
                (IOrganizationServiceFactory)serviceProvider.GetService(typeof(IOrganizationServiceFactory));

            // Use SYSTEM user so validation works even if end user cannot read inventory table
            IOrganizationService service = serviceFactory.CreateOrganizationService(null);

            try
            {
                if (!string.Equals(context.MessageName, "Update", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(context.MessageName, "Create", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (!context.InputParameters.Contains("Target") ||
                    !(context.InputParameters["Target"] is Entity target))
                    return;

                if (!string.Equals(target.LogicalName, EntityName, StringComparison.OrdinalIgnoreCase))
                    return;

                Entity preImage = null;
                if (context.PreEntityImages.Contains("PreImage"))
                {
                    preImage = context.PreEntityImages["PreImage"];
                }

                EntityReference productRef = GetLookupValue(target, preImage, ProductField);
                EntityReference warehouseRef = GetLookupValue(target, preImage, FromWarehouseField);
                decimal shippedQty = GetDecimalValue(target, preImage, ShippedQtyField);

                tracingService.Trace($"Product: {(productRef != null ? productRef.Id.ToString() : "null")}");
                tracingService.Trace($"Warehouse: {(warehouseRef != null ? warehouseRef.Id.ToString() : "null")}");
                tracingService.Trace($"ShippedQty: {shippedQty}");

                if (productRef == null)
                {
                    throw new InvalidPluginExecutionException(
                        $"Product is missing, please fill it and try again.");
                }
                // Nothing to validate if required fields are missing
                if (warehouseRef == null)
                {
                    throw new InvalidPluginExecutionException(
                        $"Warehouse is missing, please fill it and try again.");
                }

                if (shippedQty <= 0)
                    return;

                decimal onHandQty = GetOnHandQuantity(service, tracingService, productRef.Id, warehouseRef.Id);

                tracingService.Trace($"OnHandQty: {onHandQty}");

                if (shippedQty > onHandQty)
                {
                    string productName = string.IsNullOrWhiteSpace(productRef.Name) ? "selected product" : productRef.Name;
                    string warehouseName = string.IsNullOrWhiteSpace(warehouseRef.Name) ? "selected warehouse" : warehouseRef.Name;

                    throw new InvalidPluginExecutionException(
                        $"Shipped quantity ({FormatNumber(shippedQty)}) exceeds available on-hand quantity ({FormatNumber(onHandQty)}) " +
                        $"for product '{productName}' in warehouse '{warehouseName}'.");
                }
            }
            catch (InvalidPluginExecutionException)
            {
                throw;
            }
            catch (Exception ex)
            {
                tracingService.Trace("ValidateShippedQtyAgainstOnHand Error: " + ex);
                throw new InvalidPluginExecutionException("An error occurred while validating shipped quantity against on-hand quantity.");
            }
        }

        private static EntityReference GetLookupValue(Entity target, Entity preImage, string attributeName)
        {
            if (target != null && target.Contains(attributeName))
                return target.GetAttributeValue<EntityReference>(attributeName);

            if (preImage != null && preImage.Contains(attributeName))
                return preImage.GetAttributeValue<EntityReference>(attributeName);

            return null;
        }

        private static decimal GetDecimalValue(Entity target, Entity preImage, string attributeName)
        {
            object value = null;

            if (target != null && target.Contains(attributeName))
                value = target[attributeName];
            else if (preImage != null && preImage.Contains(attributeName))
                value = preImage[attributeName];

            return ConvertToDecimal(value);
        }

        private static decimal ConvertToDecimal(object value)
        {
            if (value == null)
                return 0m;

            if (value is decimal dec)
                return dec;

            if (value is double dbl)
                return Convert.ToDecimal(dbl);

            if (value is float flt)
                return Convert.ToDecimal(flt);

            if (value is int i)
                return i;

            if (value is long l)
                return l;

            if (decimal.TryParse(value.ToString(), out decimal parsed))
                return parsed;

            return 0m;
        }

        private static decimal GetOnHandQuantity(IOrganizationService service, ITracingService tracingService, Guid productId, Guid warehouseId)
        {
            QueryExpression query = new QueryExpression(ProductInventoryEntity)
            {
                ColumnSet = new ColumnSet(QtyOnHandField1),
                NoLock = true
            };

            query.Criteria.AddCondition(InventoryProductField, ConditionOperator.Equal, productId);
            query.Criteria.AddCondition(InventoryWarehouseField, ConditionOperator.Equal, warehouseId);

            // Optional: active records only
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);

            EntityCollection result = service.RetrieveMultiple(query);

            if (result == null || result.Entities == null || result.Entities.Count == 0)
            {
                tracingService.Trace("No product inventory record found. Treating on-hand as 0.");
                return 0m;
            }

            decimal totalOnHand = 0m;

            foreach (var record in result.Entities)
            {
                decimal qty = 0m;

                if (record.Contains(QtyOnHandField1))
                    qty = ConvertToDecimal(record[QtyOnHandField1]);

                totalOnHand += qty;
            }

            return totalOnHand;
        }

        private static string FormatNumber(decimal value)
        {
            return value % 1 == 0 ? value.ToString("0") : value.ToString("0.##");
        }
    }
}
