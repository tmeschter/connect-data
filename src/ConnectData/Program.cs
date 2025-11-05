
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Azure.Core;
using Azure.Identity;
using Microsoft.VisualStudio.Services.WebApi;
using Microsoft.TeamFoundation.Core.WebApi;

// Parse command line arguments
Arguments arguments = ParseArguments(args);

if (!arguments.IsValid)
{
    ShowUsage();
    return 1;
}

Console.WriteLine($"Date: {arguments.Date:MM/dd/yyyy}");
Console.WriteLine($"Projects: {string.Join(", ", arguments.Projects)}");
Console.WriteLine($"Output Directory: {arguments.OutputDir ?? "(not specified)"}");
Console.WriteLine($"Include Azure DevOps: {arguments.IncludeAzDO}");
Console.WriteLine($"Include GitHub: {arguments.IncludeGitHub}");
Console.WriteLine();

Report[] azdoWorkItemReports = [
    new("Work Items filed by Me",
        "WorkItemsFiledByMe.md",
        """
        SELECT
            [System.Id]
        FROM workitems
        WHERE
            [System.TeamProject] = '{1}'
            AND [System.WorkItemType] IN ('Bug', 'Task', 'User Story', 'Scenario', 'Experience')
            AND [System.CreatedBy] = @me
            AND [System.CreatedDate] >= '{0:yyyy-MM-dd}T00:00:00.0000000'
        ORDER BY [System.CreatedDate] DESC        
        """,
        [
            new("System.Id", "ID"),
            new("System.Title", "Title"),
            new("System.State", "State"),
            new("Microsoft.VSTS.Common.ResolvedDate", "Resolved Date"),
            new("System.WorkItemType", "Type"),
            new("System.TeamProject", "Project"),
            new("System.Description", "Description"),
            new("Microsoft.VSTS.TCM.ReproSteps", "Repro Steps")
        ]),

    new("Bugs Resolved by Me",
        "BugsResolvedByMe.md",
        """
        SELECT
            [System.Id]
        FROM workitems
        WHERE
            [System.TeamProject] = '{1}'
            AND [System.WorkItemType] IN ('Bug', 'Task', 'User Story', 'Scenario', 'Experience')
            AND [System.State] <> ''
            AND [Microsoft.VSTS.Common.ResolvedBy] = @me
            AND [Microsoft.VSTS.Common.ResolvedDate] >= '{0:yyyy-MM-dd}T00:00:00.0000000'
        ORDER BY [Microsoft.VSTS.Common.ResolvedDate]
        """,
        [
            new("System.Id", "ID"),
            new("System.Title", "Title"),
            new("System.State", "State"),
            new("Microsoft.VSTS.Common.ResolvedDate", "Resolved Date"),
            new("System.WorkItemType", "Type"),
            new("System.TeamProject", "Project"),
            new("Microsoft.VSTS.TCM.ReproSteps", "Repro Steps")
        ]),

    new("Non-Bug Work Items Resolved by Me",
        "NonBugWorkItemsResolvedByMe.md",
        """
        SELECT
            [System.Id]
        FROM workitems
        WHERE
            [System.TeamProject] = '{1}'
            AND [System.WorkItemType] IN ('Task', 'User Story', 'Scenario', 'Experience')
            AND [Microsoft.VSTS.Common.ClosedDate] >= '{0:yyyy-MM-dd}T00:00:00.0000000'
            AND (
                (
                    [System.State] <> ''
                    AND [Microsoft.VSTS.Common.ClosedBy] = @me
                )
                OR (
                    [System.State] = 'Completed'
                    AND [System.AssignedTo] = @me
                )
            )
        ORDER BY [Microsoft.VSTS.Common.ClosedDate]
        """,
        [
            new("System.Id", "ID"),
            new("System.Title", "Title"),
            new("System.State", "State"),
            new("System.WorkItemType", "Type"),
            new("System.TeamProject", "Project"),
            new("Microsoft.VSTS.Common.ClosedDate", "Closed Date"),
            new("System.Description", "Description")
        ])
];

ChainedTokenCredential credential = new(new VisualStudioCredential(), new AzureCliCredential());
AccessToken token = await credential.GetTokenAsync(
    new TokenRequestContext(["499b84ac-1321-427f-aa17-267ca6975798/.default"]));

using HttpClient http = new()
{
    DefaultRequestHeaders =
    {
        Authorization = new AuthenticationHeaderValue("Bearer", token.Token)
    }
};

string org = "DevDiv";

if (arguments.IncludeAzDO)
{
    // Generate AzDO work item reports
    foreach (Report report in azdoWorkItemReports)
    {
        Console.WriteLine($"\n--- Generating report: {report.DisplayName} ---");
        List<WorkItem> allWorkItems = new();
        
        foreach (string project in arguments.Projects)
        {
            Console.WriteLine($"\nProject: {project}");
            WorkItem[] workItems = await RunWiqlQueryAsync(http, org, project, arguments.Date, report);
            
            Console.WriteLine($"Found {workItems.Length} work items.");
            
            allWorkItems.AddRange(workItems);
        }
        
        // Generate markdown file if output directory is specified
        if (!string.IsNullOrEmpty(arguments.OutputDir))
        {
            await GenerateMarkdownReportAsync(report, allWorkItems.ToArray(), arguments.OutputDir);
        }
    }

    // Generate AzDO PR reports
    Console.WriteLine($"\n--- Generating PR report: Pull Requests Merged by Me ---");

    var allPullRequestsByProject = new Dictionary<string, PullRequest[]>();

    foreach (string project in arguments.Projects)
    {
        Console.WriteLine($"\nProject: {project}");
        PullRequest[] pullRequests = await GetMergedPullRequestsAsync(http, org, project, arguments.Date);
        
        Console.WriteLine($"Found {pullRequests.Length} merged pull requests.");
        
        if (pullRequests.Length > 0)
        {
            allPullRequestsByProject[project] = pullRequests;
        }
    }

    // Generate consolidated PR markdown file if output directory is specified
    if (!string.IsNullOrEmpty(arguments.OutputDir) && allPullRequestsByProject.Any())
    {
        await GenerateConsolidatedPRMarkdownReportAsync(allPullRequestsByProject, arguments.OutputDir);
    }
}
else
{
    Console.WriteLine("\nSkipping Azure DevOps reports (--includeAzDO is false)");
}

// Generate GitHub reports
if (arguments.IncludeGitHub)
{
    Console.WriteLine($"\n--- Generating GitHub reports ---");

    try
    {
        string githubToken = await GetGitHubTokenFromCLI();
        
        if (!string.IsNullOrEmpty(githubToken))
        {
            using HttpClient githubHttp = new()
            {
                DefaultRequestHeaders =
                {
                    Authorization = new AuthenticationHeaderValue("Bearer", githubToken),
                    UserAgent = { new System.Net.Http.Headers.ProductInfoHeaderValue("ConnectData", "1.0") }
                }
            };

            string githubUsername = await GetGitHubUsernameAsync(githubHttp);
            
            if (!string.IsNullOrEmpty(githubUsername))
            {
                Console.WriteLine($"GitHub Username: {githubUsername}");
                
                // Search for issues created after the date
                Console.WriteLine($"\n--- Searching for GitHub Issues created after {arguments.Date:MM/dd/yyyy} ---");
                GitHubIssue[] githubIssues = await SearchGitHubIssuesOnlyAsync(githubHttp, githubUsername, arguments.Date);
                Console.WriteLine($"Found {githubIssues.Length} GitHub issues.");
                
                // Search for PRs completed after the date  
                Console.WriteLine($"\n--- Searching for GitHub Pull Requests completed after {arguments.Date:MM/dd/yyyy} ---");
                GitHubIssue[] githubPRs = await SearchGitHubPullRequestsAsync(githubHttp, githubUsername, arguments.Date);
                Console.WriteLine($"Found {githubPRs.Length} GitHub pull requests.");
                
                // Generate separate markdown files if output directory is specified
                if (!string.IsNullOrEmpty(arguments.OutputDir))
                {
                    if (githubIssues.Length > 0)
                    {
                        await GenerateGitHubIssuesMarkdownReportAsync(githubIssues, arguments.OutputDir);
                    }
                    
                    if (githubPRs.Length > 0)
                    {
                        await GenerateGitHubPullRequestsMarkdownReportAsync(githubPRs, arguments.OutputDir);
                    }
                }
            }
            else
            {
                Console.WriteLine("Warning: Could not determine GitHub username");
            }
        }
        else
        {
            Console.WriteLine("Warning: Could not authenticate with GitHub. Make sure 'gh auth login' has been run.");
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Error generating GitHub reports: {ex.Message}");
    }
}
else
{
    Console.WriteLine("\nSkipping GitHub reports (--includeGitHub is false)");
}

return 0;

static async Task<WorkItem[]> RunWiqlQueryAsync(HttpClient http, string organization, string project, DateTime date, Report report)
{
    try
    {
        // Format the query template with the date and project parameters
        string formattedQuery = string.Format(report.QueryTemplate, date, project);
        QueryBody wiqlQuery = new(formattedQuery);

        string json = JsonSerializer.Serialize(wiqlQuery);
        StringContent content = new StringContent(json, Encoding.UTF8, "application/json");

        HttpResponseMessage response = await http.PostAsync(
            $"https://dev.azure.com/{organization}/{project}/_apis/wit/wiql?$top=100&api-version=6.1-preview.2",
            content);

        if (response.IsSuccessStatusCode)
        {
            string responseContent = await response.Content.ReadAsStringAsync();
            WiqlQueryResult? queryResult = JsonSerializer.Deserialize<WiqlQueryResult>(responseContent);
            
            if (queryResult?.workItems != null && queryResult.workItems.Length > 0)
            {
                // Get detailed work item information using the fields defined in the report
                string workItemIds = string.Join(",", queryResult.workItems.Select(wi => wi.id));
                string fieldsParam = string.Join(",", report.Fields.Select(f => f.Name));

                HttpResponseMessage detailResponse = await http.GetAsync(
                    $"https://dev.azure.com/{organization}/_apis/wit/workitems?ids={workItemIds}&fields={fieldsParam}&api-version=6.1-preview.3");
                
                if (detailResponse.IsSuccessStatusCode)
                {
                    string detailContent = await detailResponse.Content.ReadAsStringAsync();
                    WorkItemsResponse? workItems = JsonSerializer.Deserialize<WorkItemsResponse>(detailContent);

                    return workItems?.value ?? [];
                }
            }
        }
        
        return [];
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Error executing WIQL query: {ex.Message}");
        return [];
    }
}

static async Task GenerateMarkdownReportAsync(Report report, WorkItem[] workItems, string outputDir)
{
    try
    {
        // Ensure output directory exists
        Directory.CreateDirectory(outputDir);
        
        string filePath = Path.Combine(outputDir, report.FileName);
        
        using StreamWriter writer = new StreamWriter(filePath);
        
        // Write markdown header
        await writer.WriteLineAsync($"# {report.DisplayName}");
        await writer.WriteLineAsync();
        await writer.WriteLineAsync($"Report generated on: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        await writer.WriteLineAsync($"Total work items: {workItems.Length}");
        await writer.WriteLineAsync();
        
        if (workItems.Length > 0)
        {
            // Group work items by project
            IOrderedEnumerable<IGrouping<string, WorkItem>> workItemsByProject = workItems
                .GroupBy(wi => wi.fields != null && wi.fields.ContainsKey("System.TeamProject") 
                    ? wi.fields["System.TeamProject"]?.ToString() ?? "Unknown" : "Unknown")
                .OrderBy(g => g.Key);
            
            foreach (IGrouping<string, WorkItem> projectGroup in workItemsByProject)
            {
                // Write project header
                await writer.WriteLineAsync($"## {projectGroup.Key}");
                await writer.WriteLineAsync();
                await writer.WriteLineAsync($"Work items in this project: {projectGroup.Count()}");
                await writer.WriteLineAsync();
                
                // Write work items as level 3 headings with details
                foreach (WorkItem workItem in projectGroup)
                {
                    Dictionary<string, object>? fields = workItem.fields;
                    
                    // Use the first field (typically ID) and second field (typically Title) for the heading
                    string id = fields != null && fields.ContainsKey(report.Fields[0].Name) 
                        ? fields[report.Fields[0].Name]?.ToString() ?? "" : "";
                    string title = fields != null && fields.ContainsKey(report.Fields[1].Name) 
                        ? fields[report.Fields[1].Name]?.ToString() ?? "" : "";
                    
                    await writer.WriteLineAsync($"### {id} - {EscapeMarkdown(title)}");
                    await writer.WriteLineAsync();
                    
                    // Write all fields as a list
                    foreach (ReportField field in report.Fields)
                    {
                        string value = fields != null && fields.ContainsKey(field.Name) 
                            ? EscapeMarkdown(fields[field.Name]?.ToString() ?? "") : "";
                        await writer.WriteLineAsync($"- **{field.DisplayName}**: {value}");
                    }
                    
                    await writer.WriteLineAsync();
                }
            }
        }
        else
        {
            await writer.WriteLineAsync("No work items found matching the criteria.");
        }
        
        Console.WriteLine($"Generated markdown report: {filePath}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Error generating markdown report for {report.DisplayName}: {ex.Message}");
    }
}

static string EscapeMarkdown(string text)
{
    if (string.IsNullOrEmpty(text))
        return text;
        
    // Escape pipe characters that would interfere with markdown tables
    return text.Replace("|", "\\|").Replace("\n", " ").Replace("\r", "");
}

static async Task<PullRequest[]> GetMergedPullRequestsAsync(HttpClient http, string organization, string project, DateTime mergeDate)
{
    try
    {
        // First get the current user's ID to filter PRs they merged
        string userUrl = $"https://dev.azure.com/{organization}/_apis/connectionData?api-version=7.1-preview.1";
        var userResponse = await http.GetStringAsync(userUrl);
        var userData = JsonSerializer.Deserialize<JsonElement>(userResponse);
        string? currentUserId = userData.GetProperty("authenticatedUser").GetProperty("id").GetString();
        
        if (string.IsNullOrEmpty(currentUserId))
        {
            Console.WriteLine("Warning: Could not determine current user ID for PR filtering");
            return Array.Empty<PullRequest>();
        }
        
        // Single API call to get all completed PRs across all repositories in the project
        string minTime = mergeDate.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        string prUrl = $"https://dev.azure.com/{organization}/{project}/_apis/git/pullrequests" +
                      $"?searchCriteria.status=completed" +
                      $"&searchCriteria.creatorId={currentUserId}" +
                      $"&searchCriteria.minTime={minTime}" +
                      $"&searchCriteria.queryTimeRangeType=closed" +
                      $"&$top=1000" +
                      $"&api-version=7.1-preview.1";
        
        var prResponse = await http.GetStringAsync(prUrl);
        var prData = JsonSerializer.Deserialize<PullRequestResponse>(prResponse);
        
        if (prData?.value != null && prData.value.Length > 0)
        {
            // Get full details for each PR (including complete description)
            var fullPullRequests = new List<PullRequest>();
            
            foreach (var pr in prData.value)
            {
                try
                {
                    // Make individual API call to get full PR details
                    string detailUrl = $"https://dev.azure.com/{organization}/_apis/git/pullrequests/{pr.pullRequestId}" +
                                     $"?api-version=7.1-preview.1";
                    
                    var detailResponse = await http.GetStringAsync(detailUrl);
                    var fullPrData = JsonSerializer.Deserialize<PullRequest>(detailResponse);
                    
                    if (fullPrData != null)
                    {
                        fullPullRequests.Add(fullPrData);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Warning: Could not fetch full details for PR {pr.pullRequestId}: {ex.Message}");
                    // Fallback to the original PR data if detailed fetch fails
                    fullPullRequests.Add(pr);
                }
            }
            
            // PRs are already filtered by the API based on our search criteria
            return fullPullRequests
                .OrderByDescending(pr => pr.closedDate)
                .ToArray();
        }
        
        return Array.Empty<PullRequest>();
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Error fetching pull requests for project {project}: {ex.Message}");
        return Array.Empty<PullRequest>();
    }
}

static async Task GenerateConsolidatedPRMarkdownReportAsync(Dictionary<string, PullRequest[]> pullRequestsByProject, string outputDir)
{
    try
    {
        string fileName = "PullRequestsMergedByMe.md";
        string filePath = Path.Combine(outputDir, fileName);
        
        using var writer = new StreamWriter(filePath);
        await writer.WriteLineAsync("# Pull Requests Merged by Me");
        await writer.WriteLineAsync($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        await writer.WriteLineAsync();
        
        int totalPRs = pullRequestsByProject.Values.Sum(prs => prs.Length);
        await writer.WriteLineAsync($"Total pull requests: {totalPRs}");
        await writer.WriteLineAsync();
        
        foreach (var projectGroup in pullRequestsByProject.OrderBy(kvp => kvp.Key))
        {
            string projectName = projectGroup.Key;
            var pullRequests = projectGroup.Value;
            
            await writer.WriteLineAsync($"## {projectName}");
            await writer.WriteLineAsync();
            
            if (pullRequests.Length > 0)
            {
                // Group by repository within the project
                var groupedByRepo = pullRequests.GroupBy(pr => pr.repository?.name ?? "Unknown Repository");
                
                foreach (var repoGroup in groupedByRepo.OrderBy(g => g.Key))
                {
                    await writer.WriteLineAsync($"### {repoGroup.Key}");
                    await writer.WriteLineAsync();
                    
                    // Sort PRs by merge date (most recent first)
                    var sortedPRs = repoGroup.OrderByDescending(pr => pr.closedDate ?? DateTime.MinValue);
                    
                    foreach (var pr in sortedPRs)
                    {
                        string mergeDate = pr.closedDate?.ToString("yyyy-MM-dd") ?? "Unknown";
                        string description = !string.IsNullOrEmpty(pr.description) 
                            ? EscapeMarkdown(pr.description) 
                            : "No description provided";
                        
                        await writer.WriteLineAsync($"#### PR #{pr.pullRequestId} - {EscapeMarkdown(pr.title ?? "No Title")}");
                        await writer.WriteLineAsync();
                        await writer.WriteLineAsync($"- **Merge Date**: {mergeDate}");
                        await writer.WriteLineAsync($"- **Created By**: {pr.createdBy?.displayName ?? "Unknown"}");
                        await writer.WriteLineAsync($"- **Description**: {description}");
                        await writer.WriteLineAsync();
                    }
                }
            }
            else
            {
                await writer.WriteLineAsync("No merged pull requests found for this project.");
                await writer.WriteLineAsync();
            }
        }
        
        Console.WriteLine($"Generated consolidated PR markdown report: {filePath}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Error generating consolidated PR markdown report: {ex.Message}");
    }
}

static async Task<string> GetGitHubTokenFromCLI()
{
    try
    {
        var process = new System.Diagnostics.Process()
        {
            StartInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "gh",
                Arguments = "auth token",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        
        process.Start();
        string token = await process.StandardOutput.ReadToEndAsync();
        string error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        
        if (process.ExitCode != 0)
        {
            Console.WriteLine($"Error getting GitHub token: {error}");
            return string.Empty;
        }
        
        return token.Trim();
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Error getting GitHub token from CLI: {ex.Message}");
        return string.Empty;
    }
}

static async Task<string> GetGitHubUsernameAsync(HttpClient http)
{
    try
    {
        HttpResponseMessage response = await http.GetAsync("https://api.github.com/user");
        
        if (response.IsSuccessStatusCode)
        {
            string content = await response.Content.ReadAsStringAsync();
            GitHubAuthenticatedUser? user = JsonSerializer.Deserialize<GitHubAuthenticatedUser>(content);
            return user?.login ?? string.Empty;
        }
        else
        {
            Console.WriteLine($"Error getting GitHub username: {response.StatusCode}");
            return string.Empty;
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Error getting GitHub username: {ex.Message}");
        return string.Empty;
    }
}

static async Task<GitHubIssue[]> SearchGitHubIssuesOnlyAsync(HttpClient http, string username, DateTime since)
{
    try
    {
        // Format date for GitHub API (ISO 8601)
        string sinceDate = since.ToString("yyyy-MM-dd");
        
        // Search for issues only (not pull requests) authored by the user
        Console.WriteLine($"Searching GitHub for issues by user: {username} since {sinceDate}");
        
        // Search specifically for issues (excludes pull requests)
        string searchQuery = $"author:{username} is:issue created:>={sinceDate}";
        string url = $"https://api.github.com/search/issues?q={Uri.EscapeDataString(searchQuery)}&sort=created&order=desc&per_page=100";
        
        Console.WriteLine($"GitHub issues search URL: {url}");
        
        HttpResponseMessage response = await http.GetAsync(url);
        
        if (response.IsSuccessStatusCode)
        {
            string content = await response.Content.ReadAsStringAsync();
            GitHubSearchResult? result = JsonSerializer.Deserialize<GitHubSearchResult>(content);
            
            Console.WriteLine($"GitHub issues search returned {result?.total_count ?? 0} total results");
            return result?.items ?? Array.Empty<GitHubIssue>();
        }
        else
        {
            Console.WriteLine($"GitHub API error: {response.StatusCode}");
            string errorContent = await response.Content.ReadAsStringAsync();
            Console.WriteLine($"Error details: {errorContent}");
            
            // If the search fails, try a simpler approach - just search by user without date filter
            Console.WriteLine("Trying simplified search without date filter...");
            
            string simpleQuery = $"author:{username} is:issue";
            string simpleUrl = $"https://api.github.com/search/issues?q={Uri.EscapeDataString(simpleQuery)}&sort=created&order=desc&per_page=100";
            
            HttpResponseMessage simpleResponse = await http.GetAsync(simpleUrl);
            
            if (simpleResponse.IsSuccessStatusCode)
            {
                string simpleContent = await simpleResponse.Content.ReadAsStringAsync();
                GitHubSearchResult? simpleResult = JsonSerializer.Deserialize<GitHubSearchResult>(simpleContent);
                
                // Filter results by date on the client side
                if (simpleResult?.items != null)
                {
                    var filteredItems = simpleResult.items.Where(i => i.created_at >= since).ToArray();
                    Console.WriteLine($"Filtered {simpleResult.items.Length} results to {filteredItems.Length} items created after {sinceDate}");
                    return filteredItems;
                }
            }
            else
            {
                string simpleErrorContent = await simpleResponse.Content.ReadAsStringAsync();
                Console.WriteLine($"Simple search also failed: {simpleResponse.StatusCode} - {simpleErrorContent}");
            }
            
            return Array.Empty<GitHubIssue>();
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Error searching GitHub issues: {ex.Message}");
        return Array.Empty<GitHubIssue>();
    }
}

static async Task<GitHubIssue[]> SearchGitHubPullRequestsAsync(HttpClient http, string username, DateTime since)
{
    try
    {
        // Format date for GitHub API (ISO 8601)
        string sinceDate = since.ToString("yyyy-MM-dd");
        
        // Search for pull requests authored by the user that were updated/merged after the date
        Console.WriteLine($"Searching GitHub for pull requests by user: {username} updated since {sinceDate}");
        
        // Search specifically for pull requests, using updated date to catch merged PRs
        string searchQuery = $"author:{username} is:pr is:merged closed:>={sinceDate}";
        string url = $"https://api.github.com/search/issues?q={Uri.EscapeDataString(searchQuery)}&sort=closed&order=desc&per_page=100";
        
        Console.WriteLine($"GitHub pull requests search URL: {url}");
        
        HttpResponseMessage response = await http.GetAsync(url);
        
        if (response.IsSuccessStatusCode)
        {
            string content = await response.Content.ReadAsStringAsync();
            GitHubSearchResult? result = JsonSerializer.Deserialize<GitHubSearchResult>(content);
            
            Console.WriteLine($"GitHub pull requests search returned {result?.total_count ?? 0} total results");
            return result?.items ?? Array.Empty<GitHubIssue>();
        }
        else
        {
            Console.WriteLine($"GitHub API error: {response.StatusCode}");
            string errorContent = await response.Content.ReadAsStringAsync();
            Console.WriteLine($"Error details: {errorContent}");
            
            // If the search fails, try a simpler approach - just search by user without date filter
            Console.WriteLine("Trying simplified search without date filter...");
            
            string simpleQuery = $"author:{username} is:pr is:merged";
            string simpleUrl = $"https://api.github.com/search/issues?q={Uri.EscapeDataString(simpleQuery)}&sort=closed&order=desc&per_page=100";
            
            HttpResponseMessage simpleResponse = await http.GetAsync(simpleUrl);
            
            if (simpleResponse.IsSuccessStatusCode)
            {
                string simpleContent = await simpleResponse.Content.ReadAsStringAsync();
                GitHubSearchResult? simpleResult = JsonSerializer.Deserialize<GitHubSearchResult>(simpleContent);
                
                // Filter results by updated date on the client side
                if (simpleResult?.items != null)
                {
                    var filteredItems = simpleResult.items.Where(i => i.updated_at >= since).ToArray();
                    Console.WriteLine($"Filtered {simpleResult.items.Length} results to {filteredItems.Length} items updated after {sinceDate}");
                    return filteredItems;
                }
            }
            else
            {
                string simpleErrorContent = await simpleResponse.Content.ReadAsStringAsync();
                Console.WriteLine($"Simple search also failed: {simpleResponse.StatusCode} - {simpleErrorContent}");
            }
            
            return Array.Empty<GitHubIssue>();
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Error searching GitHub pull requests: {ex.Message}");
        return Array.Empty<GitHubIssue>();
    }
}

static async Task GenerateGitHubIssuesMarkdownReportAsync(GitHubIssue[] issues, string outputDir)
{
    try
    {
        // Ensure output directory exists
        Directory.CreateDirectory(outputDir);
        
        string fileName = "GitHubIssuesCreatedByMe.md";
        string filePath = Path.Combine(outputDir, fileName);
        
        using var writer = new StreamWriter(filePath);
        await writer.WriteLineAsync("# GitHub Issues Created by Me");
        await writer.WriteLineAsync($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        await writer.WriteLineAsync();
        
        await writer.WriteLineAsync($"Total issues: {issues.Length}");
        await writer.WriteLineAsync();
        
        if (issues.Length > 0)
        {
            // Group by repository - extract repository name from URL
            var issuesByRepo = issues.GroupBy(i => ExtractRepositoryNameFromUrl(i.repository_url));
            
            foreach (var repoGroup in issuesByRepo.OrderBy(g => g.Key))
            {
                await writer.WriteLineAsync($"## {repoGroup.Key}");
                await writer.WriteLineAsync();
                
                foreach (var issue in repoGroup.OrderByDescending(i => i.created_at))
                {
                    string createDate = issue.created_at.ToString("yyyy-MM-dd");
                    string description = !string.IsNullOrEmpty(issue.body) 
                        ? EscapeMarkdown(issue.body) 
                        : "No description provided";
                    
                    await writer.WriteLineAsync($"### Issue #{issue.number} - {EscapeMarkdown(issue.title ?? "No Title")}");
                    await writer.WriteLineAsync();
                    await writer.WriteLineAsync($"- **Created Date**: {createDate}");
                    await writer.WriteLineAsync($"- **State**: {issue.state}");
                    await writer.WriteLineAsync($"- **URL**: {issue.html_url}");
                    if (issue.labels != null && issue.labels.Length > 0)
                    {
                        var labelNames = string.Join(", ", issue.labels.Select(l => l.name));
                        await writer.WriteLineAsync($"- **Labels**: {EscapeMarkdown(labelNames)}");
                    }
                    await writer.WriteLineAsync($"- **Description**: {description}");
                    await writer.WriteLineAsync();
                }
            }
        }
        else
        {
            await writer.WriteLineAsync("No issues found matching the criteria.");
        }
        
        Console.WriteLine($"Generated GitHub issues markdown report: {filePath}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Error generating GitHub issues markdown report: {ex.Message}");
    }
}

static async Task GenerateGitHubPullRequestsMarkdownReportAsync(GitHubIssue[] pullRequests, string outputDir)
{
    try
    {
        // Ensure output directory exists
        Directory.CreateDirectory(outputDir);
        
        string fileName = "GitHubPullRequestsCompletedByMe.md";
        string filePath = Path.Combine(outputDir, fileName);
        
        using var writer = new StreamWriter(filePath);
        await writer.WriteLineAsync("# GitHub Pull Requests Completed by Me");
        await writer.WriteLineAsync($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        await writer.WriteLineAsync();
        
        await writer.WriteLineAsync($"Total pull requests: {pullRequests.Length}");
        await writer.WriteLineAsync();
        
        if (pullRequests.Length > 0)
        {
            // Group by repository - extract repository name from URL
            var prsByRepo = pullRequests.GroupBy(pr => ExtractRepositoryNameFromUrl(pr.repository_url));
            
            foreach (var repoGroup in prsByRepo.OrderBy(g => g.Key))
            {
                await writer.WriteLineAsync($"## {repoGroup.Key}");
                await writer.WriteLineAsync();
                
                foreach (var pr in repoGroup.OrderByDescending(pr => pr.closed_at ?? pr.updated_at))
                {
                    string createDate = pr.created_at.ToString("yyyy-MM-dd");
                    string closedDate = pr.closed_at?.ToString("yyyy-MM-dd") ?? "Not closed";
                    string description = !string.IsNullOrEmpty(pr.body) 
                        ? EscapeMarkdown(pr.body) 
                        : "No description provided";
                    
                    await writer.WriteLineAsync($"### PR #{pr.number} - {EscapeMarkdown(pr.title ?? "No Title")}");
                    await writer.WriteLineAsync();
                    await writer.WriteLineAsync($"- **Created Date**: {createDate}");
                    await writer.WriteLineAsync($"- **Merged/Closed Date**: {closedDate}");
                    await writer.WriteLineAsync($"- **State**: {pr.state}");
                    await writer.WriteLineAsync($"- **URL**: {pr.html_url}");
                    if (pr.labels != null && pr.labels.Length > 0)
                    {
                        var labelNames = string.Join(", ", pr.labels.Select(l => l.name));
                        await writer.WriteLineAsync($"- **Labels**: {EscapeMarkdown(labelNames)}");
                    }
                    await writer.WriteLineAsync($"- **Description**: {description}");
                    await writer.WriteLineAsync();
                }
            }
        }
        else
        {
            await writer.WriteLineAsync("No pull requests found matching the criteria.");
        }
        
        Console.WriteLine($"Generated GitHub pull requests markdown report: {filePath}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Error generating GitHub pull requests markdown report: {ex.Message}");
    }
}

static string ExtractRepositoryNameFromUrl(string? repositoryUrl)
{
    if (string.IsNullOrEmpty(repositoryUrl))
        return "Unknown Repository";
    
    try
    {
        // Repository URL format: https://api.github.com/repos/owner/repo
        // Extract owner/repo from the URL
        var uri = new Uri(repositoryUrl);
        var pathSegments = uri.AbsolutePath.Trim('/').Split('/');
        
        if (pathSegments.Length >= 3 && pathSegments[0] == "repos")
        {
            return $"{pathSegments[1]}/{pathSegments[2]}"; // owner/repo
        }
        
        return "Unknown Repository";
    }
    catch
    {
        return "Unknown Repository";
    }
}

static Arguments ParseArguments(string[] args)
{
    Arguments arguments = new();
    
    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i].ToLower())
        {
            case "--date":
            case "-d":
                if (i + 1 < args.Length)
                {
                    if (DateTime.TryParseExact(args[i + 1], "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date))
                    {
                        arguments.Date = date;
                        i++; // Skip the next argument as it's the date value
                    }
                    else
                    {
                        Console.WriteLine($"Error: Invalid date format '{args[i + 1]}'. Expected format: MM/dd/yyyy");
                        arguments.IsValid = false;
                    }
                }
                else
                {
                    Console.WriteLine("Error: --date requires a value");
                    arguments.IsValid = false;
                }
                break;
                
            case "--project":
            case "-p":
                if (i + 1 < args.Length)
                {
                    arguments.Projects.Add(args[i + 1]);
                    i++; // Skip the next argument as it's the project value
                }
                else
                {
                    Console.WriteLine("Error: --project requires a value");
                    arguments.IsValid = false;
                }
                break;
                
            case "--outputdir":
            case "-o":
                if (i + 1 < args.Length)
                {
                    arguments.OutputDir = args[i + 1];
                    i++; // Skip the next argument as it's the output directory value
                }
                else
                {
                    Console.WriteLine("Error: --outputdir requires a value");
                    arguments.IsValid = false;
                }
                break;
                
            case "--includeazdo":
                if (i + 1 < args.Length && bool.TryParse(args[i + 1], out bool azDoValue))
                {
                    arguments.IncludeAzDO = azDoValue;
                    i++; // Skip the next argument as it's the boolean value
                }
                else
                {
                    Console.WriteLine("Error: --includeAzDO requires a boolean value (true/false)");
                    arguments.IsValid = false;
                }
                break;
                
            case "--includegithub":
                if (i + 1 < args.Length && bool.TryParse(args[i + 1], out bool gitHubValue))
                {
                    arguments.IncludeGitHub = gitHubValue;
                    i++; // Skip the next argument as it's the boolean value
                }
                else
                {
                    Console.WriteLine("Error: --includeGitHub requires a boolean value (true/false)");
                    arguments.IsValid = false;
                }
                break;
                
            default:
                Console.WriteLine($"Error: Unknown argument '{args[i]}'");
                arguments.IsValid = false;
                break;
        }
    }
    
    // Validate required arguments
    if (arguments.Date == DateTime.MinValue)
    {
        Console.WriteLine("Error: --date argument is required");
        arguments.IsValid = false;
    }
    
    if (arguments.Projects.Count == 0)
    {
        Console.WriteLine("Error: At least one --project argument is required");
        arguments.IsValid = false;
    }
    
    return arguments;
}

static void ShowUsage()
{
    Console.WriteLine("Usage: ConnectData --date <MM/dd/yyyy> --project <project1> [--project <project2>] [--outputdir <directory>] [--includeAzDO <true/false>] [--includeGitHub <true/false>] ...");
    Console.WriteLine();
    Console.WriteLine("Arguments:");
    Console.WriteLine("  --date, -d       Date in MM/dd/yyyy format (required)");
    Console.WriteLine("  --project, -p    Azure DevOps project name (required, can be specified multiple times)");
    Console.WriteLine("  --outputdir, -o  Output directory for generated reports (optional)");
    Console.WriteLine("  --includeAzDO    Include Azure DevOps reports (optional, default: true)");
    Console.WriteLine("  --includeGitHub  Include GitHub reports (optional, default: true)");
    Console.WriteLine();
    Console.WriteLine("Note: Both work item reports and pull request reports will be generated.");
    Console.WriteLine();
    Console.WriteLine("Example:");
    Console.WriteLine("  ConnectData --date 12/25/2023 --project ProjectA --project ProjectB --outputdir C:\\Reports");
    Console.WriteLine("  ConnectData --date 12/25/2023 --project ProjectA --includeAzDO true --includeGitHub false");
    Console.WriteLine("  ConnectData --date 12/25/2023 --project ProjectA --includeGitHub false");
}

public class Arguments
{
    public DateTime Date { get; set; } = DateTime.MinValue;
    public List<string> Projects { get; set; } = new List<string>();
    public string? OutputDir { get; set; }
    public bool IncludeAzDO { get; set; } = true;
    public bool IncludeGitHub { get; set; } = true;
    public bool IsValid { get; set; } = true;
}

// Classes for WIQL JSON deserialization
public class WiqlQueryResult
{
    public string? queryType { get; set; }
    public DateTime asOf { get; set; }
    public WorkItemReference[]? workItems { get; set; }
}

public class WorkItemReference
{
    public int id { get; set; }
    public string? url { get; set; }
}

public class WorkItemsResponse
{
    public int count { get; set; }
    public WorkItem[]? value { get; set; }
}

public class WorkItem
{
    public int id { get; set; }
    public Dictionary<string, object>? fields { get; set; }
}

internal record QueryBody(string query);

internal record ReportField(string Name, string DisplayName);
internal record Report(string DisplayName, string FileName, string QueryTemplate, ReportField[] Fields);

// Classes for PR JSON deserialization
public class PullRequestResponse
{
    public PullRequest[]? value { get; set; }
    public int count { get; set; }
}

public class PullRequest
{
    public int pullRequestId { get; set; }
    public string? title { get; set; }
    public string? description { get; set; }
    public string? status { get; set; }
    public DateTime creationDate { get; set; }
    public DateTime? closedDate { get; set; }
    public GitUser? createdBy { get; set; }
    public GitUser? closedBy { get; set; }
    public string? sourceRefName { get; set; }  // Changed from GitRef to string
    public string? targetRefName { get; set; }  // Changed from GitRef to string
    public string? url { get; set; }
    public Repository? repository { get; set; }
}

public class GitUser
{
    public string? displayName { get; set; }
    public string? uniqueName { get; set; }
    public string? id { get; set; }
}

public class GitRef
{
    public string? name { get; set; }
}

public class Repository
{
    public string? id { get; set; }
    public string? name { get; set; }
    public string? url { get; set; }
    public TeamProject? project { get; set; }
}

public class TeamProject
{
    public string? id { get; set; }
    public string? name { get; set; }
}

public class RepoResponse
{
    public Repository[]? value { get; set; }
    public int count { get; set; }
}

// Classes for GitHub JSON deserialization
public class GitHubIssue
{
    public int number { get; set; }
    public string? title { get; set; }
    public string? body { get; set; }
    public string? state { get; set; }
    public DateTime created_at { get; set; }
    public DateTime updated_at { get; set; }
    public DateTime? closed_at { get; set; }
    public GitHubUser? user { get; set; }
    public string? repository_url { get; set; }
    public string? html_url { get; set; }
    public GitHubLabel[]? labels { get; set; }
    public GitHubPullRequest? pull_request { get; set; } // If it's a PR
}

public class GitHubUser
{
    public string? login { get; set; }
    public string? avatar_url { get; set; }
    public string? html_url { get; set; }
}

public class GitHubLabel
{
    public string? name { get; set; }
    public string? color { get; set; }
}

public class GitHubPullRequest
{
    public string? url { get; set; }
    public string? html_url { get; set; }
}

public class GitHubSearchResult
{
    public int total_count { get; set; }
    public GitHubIssue[]? items { get; set; }
}

public class GitHubAuthenticatedUser
{
    public string? login { get; set; }
    public string? name { get; set; }
    public string? email { get; set; }
}

