namespace FlowForge.Exceptions;

public class ExecutionAlreadyRunningException : ConflictException
{
    public ExecutionAlreadyRunningException(int workflowId)
        : base($"Workflow {workflowId} already has an execution currently running.")
    {
    }
}
