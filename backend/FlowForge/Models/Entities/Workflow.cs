using FlowForge.Models.Enums;

namespace FlowForge.Models.Entities;

public class Workflow
{
    public int Id { get; set; }
    public string Name { get; set; }
    public WorkflowStatus Status { get; set; }
    public int UserId { get; set; }
    public DateTime CreatedAt { get; set; }
    public User User { get; set; } = null!;
    public ICollection<Step> Steps { get; set; } = new List<Step>();
    public ICollection<Trigger> Triggers { get; set; } = new List<Trigger>();
    public ICollection<WorkflowExecution> WorkflowExecutions { get; set; } = new List<WorkflowExecution>();

    public Workflow(string name, int userId)
    {
        Name = name;
        UserId = userId;
        Status = WorkflowStatus.Draft;
        CreatedAt = DateTime.UtcNow;
    }
}
