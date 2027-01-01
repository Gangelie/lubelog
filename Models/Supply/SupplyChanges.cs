namespace CarCareTracker.Models
{
    /// <summary>
    /// Changes to the parts of a record as requested by the client.
    /// </summary>
    public class SupplyChanges
    {
        /// <summary>Parts to return to the inventory.</summary>
        public List<SupplyUsageHistory> Returned { get; set; } = new List<SupplyUsageHistory>();
        /// <summary>Parts that remain assigned according to the client, only used to detect outdated requests.</summary>
        public List<SupplyUsageHistory> Retained { get; set; } = new List<SupplyUsageHistory>();
        /// <summary>Supplies to take from the inventory.</summary>
        public List<SupplyUsage> Requested { get; set; } = new List<SupplyUsage>();
        /// <summary>Date of use.</summary>
        public DateTime Date { get; set; }
        /// <summary>Description of the record in the log of the supplies.</summary>
        public string Description { get; set; } = string.Empty;
        /// <summary>Adds the attachments of requested supplies to the record.</summary>
        public bool CopyAttachments { get; set; }
    }
}
