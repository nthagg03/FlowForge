using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using FlowForge.Models.Entities;


namespace FlowForge.Data;

public class AppDbContext : DbContext, IDataProtectionKeyContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) {}

    public DbSet<User> Users { get; set; }
    public DbSet<RefreshToken> RefreshTokens { get; set; }
    public DbSet<Workflow> Workflows {get; set;}
    public DbSet<Trigger> Triggers {get; set;}
    public DbSet<Step> Steps {get; set;}
    public DbSet<WorkflowExecution> WorkflowExecutions {get; set;}
    public DbSet<StepExecutionLog> StepExecutionLogs {get; set;}
    public DbSet<DataProtectionKey> DataProtectionKeys { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<User>()
            .HasIndex(user => user.Email)
            .IsUnique();

        modelBuilder.Entity<User>()
            .Property(user => user.Email)
            .HasMaxLength(256);

        modelBuilder.Entity<User>()
            .Property(user => user.PasswordHash)
            .HasMaxLength(256);

        modelBuilder.Entity<User>()
            .HasMany(user => user.Workflows)
            .WithOne(workflow => workflow.User)
            .HasForeignKey(workflow => workflow.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<RefreshToken>()
            .HasIndex(token => token.TokenHash)
            .IsUnique();

        modelBuilder.Entity<RefreshToken>()
            .Property(token => token.TokenHash)
            .HasMaxLength(64);

        modelBuilder.Entity<RefreshToken>()
            .HasOne(token => token.User)
            .WithMany()
            .HasForeignKey(token => token.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Workflow>()
            .HasMany(workflow => workflow.Steps)
            .WithOne(step => step.Workflow)
            .HasForeignKey(step => step.WorkflowId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Workflow>()
            .Property(workflow => workflow.Name)
            .HasMaxLength(200);

        modelBuilder.Entity<Workflow>()
            .HasMany(workflow => workflow.Triggers)
            .WithOne(trigger => trigger.Workflow)
            .HasForeignKey(trigger => trigger.WorkflowId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Workflow>()
            .HasMany(workflow => workflow.WorkflowExecutions)
            .WithOne(execution => execution.Workflow)
            .HasForeignKey(execution => execution.WorkflowId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<WorkflowExecution>()
            .HasMany(execution => execution.StepExecutionLogs)
            .WithOne(log => log.WorkflowExecution)
            .HasForeignKey(log => log.WorkflowExecutionId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<Step>()
            .HasMany(step => step.StepExecutionLogs)
            .WithOne(log => log.Step)
            .HasForeignKey(log => log.StepId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Step>()
            .HasIndex(step => new { step.WorkflowId, step.Order })
            .IsUnique();

        modelBuilder.Entity<Step>()
            .Property(step => step.ConfigJson)
            .HasMaxLength(8000);

        modelBuilder.Entity<Trigger>()
            .Property(trigger => trigger.ConfigJson)
            .HasMaxLength(8000);

        modelBuilder.Entity<WorkflowExecution>()
            .HasIndex(execution => new { execution.WorkflowId, execution.StartedAt });

        modelBuilder.Entity<WorkflowExecution>()
            .HasIndex(execution => execution.WorkflowId)
            .HasDatabaseName("IX_WorkflowExecutions_WorkflowId_ActiveRunning")
            .IsUnique()
            .HasFilter("[Status] = 0");

        modelBuilder.Entity<WorkflowExecution>()
            .Property(execution => execution.WorkflowNameSnapshot)
            .HasMaxLength(200);

        modelBuilder.Entity<WorkflowExecution>()
            .Property(execution => execution.FailureReason)
            .HasMaxLength(500);

        modelBuilder.Entity<StepExecutionLog>()
            .Property(log => log.Output)
            .HasMaxLength(2000);

        modelBuilder.Entity<StepExecutionLog>()
            .Property(log => log.OutputJson)
            .HasMaxLength(4000);
    }
}
