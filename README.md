# ConnectData

A .NET console application that generates comprehensive reports for work items and pull requests from both Azure DevOps and GitHub. The tool helps developers and project managers track contributions, bug fixes, and code reviews across multiple platforms.

## Features

- **Azure DevOps Integration**: Track work items filed, bugs resolved, and pull requests merged
- **GitHub Integration**: Track issues created and pull requests completed
- **Flexible Reporting**: Generate separate markdown reports for different types of activities
- **Conditional Execution**: Choose to run Azure DevOps, GitHub, or both platforms
- **Multi-Project Support**: Query multiple Azure DevOps projects in a single run
- **Date-Based Filtering**: Filter results by activities after a specified date

## Prerequisites

### Azure DevOps Authentication

You need to authenticate with Azure DevOps using one of these methods:

#### Option 1: Visual Studio Authentication
1. Open Visual Studio
2. Sign in with your Azure DevOps account
3. The tool will use your Visual Studio credentials automatically

#### Option 2: Azure CLI Authentication
1. Install the [Azure CLI](https://docs.microsoft.com/en-us/cli/azure/install-azure-cli)
2. Run the following command:
   ```bash
   az login
   ```
3. Follow the authentication prompts

### GitHub Authentication

To use GitHub features, you need to install and authenticate with the GitHub CLI:

1. **Install GitHub CLI**:
   - Windows: `winget install GitHub.cli` or download from [GitHub CLI releases](https://github.com/cli/cli/releases)
   - macOS: `brew install gh`
   - Linux: Follow instructions at [GitHub CLI installation](https://github.com/cli/cli#installation)

2. **Authenticate with GitHub**:
   ```bash
   gh auth login
   ```
   Follow the prompts to authenticate with your GitHub account.

### .NET Requirements

- .NET 10.0 or later
- The tool is built for Windows, macOS, and Linux

## Installation and Setup

1. **Clone the repository**:
   ```bash
   git clone <repository-url>
   cd connect-data
   ```

2. **Build the application**:
   ```bash
   dotnet build
   ```

3. **Run from source** (for development):
   ```bash
   cd src/ConnectData
   dotnet run -- [arguments]
   ```

4. **Or publish as executable**:
   ```bash
   dotnet publish -c Release -o ./publish
   ```

## Command Line Options

### Required Arguments

| Argument | Short | Description |
|----------|-------|-------------|
| `--date` | `-d` | Date in MM/dd/yyyy format - filters for activities after this date |
| `--project` | `-p` | Azure DevOps project name (can be specified multiple times) |

### Optional Arguments

| Argument | Short | Default | Description |
|----------|-------|---------|-------------|
| `--outputdir` | `-o` | *(none)* | Directory path where markdown reports will be saved |
| `--includeAzDO` |  | `true` | Include Azure DevOps reports (true/false) |
| `--includeGitHub` |  | `true` | Include GitHub reports (true/false) |

## Usage Examples

### Basic Usage

Generate reports for both Azure DevOps and GitHub:
```bash
ConnectData --date 12/01/2024 --project MyProject
```

### Multiple Projects

Query multiple Azure DevOps projects:
```bash
ConnectData --date 12/01/2024 --project ProjectA --project ProjectB --project ProjectC
```

### Save Reports to Directory

Generate reports and save them to a specific directory:
```bash
ConnectData --date 12/01/2024 --project MyProject --outputdir C:\Reports
```

### Platform-Specific Reports

Run only Azure DevOps reports:
```bash
ConnectData --date 12/01/2024 --project MyProject --includeGitHub false
```

Run only GitHub reports:
```bash
ConnectData --date 12/01/2024 --project MyProject --includeAzDO false
```

### Advanced Examples

Comprehensive report with output directory:
```bash
ConnectData --date 11/01/2024 --project WebApp --project MobileApp --outputdir D:\Reports\November
```

Testing authentication without generating reports:
```bash
ConnectData --date 12/01/2024 --project TestProject --includeAzDO false --includeGitHub false
```

Mixed platform reporting:
```bash
ConnectData --date 10/15/2024 --project Backend --project Frontend --includeAzDO true --includeGitHub false --outputdir ./monthly-reports
```

## Generated Reports

When `--outputdir` is specified, the tool generates separate markdown files:

### Azure DevOps Reports
- **Work Items Filed by Me**: Issues and tasks you created
- **Bugs Resolved by Me**: Bug work items you resolved
- **Non-Bug Work Items Resolved by Me**: Features, tasks, and other work items you completed
- **Pull Requests Merged by Me**: Code reviews and merges you completed

### GitHub Reports
- **GitHub Issues Created by Me**: Issues you opened
- **GitHub Pull Requests Completed by Me**: Pull requests you merged or closed

## Report Format

All reports are generated in Markdown format with:
- **Repository/Project grouping**: Results organized by project or repository
- **Chronological ordering**: Most recent items first
- **Rich metadata**: Titles, dates, states, and descriptions
- **Direct links**: Clickable URLs to view items in their respective platforms

## Troubleshooting

### Azure DevOps Issues

**Authentication Error**: "Response status code does not indicate success: 401 (Unauthorized)"
- Solution: Re-authenticate using Visual Studio or Azure CLI

**Project Not Found**: "Response status code does not indicate success: 404 (Not Found)"
- Solution: Verify the project name is correct and you have access to it

### GitHub Issues

**Authentication Error**: "Could not authenticate with GitHub"
- Solution: Run `gh auth login` and follow the authentication steps
- Verify: Run `gh auth status` to check authentication status

**No Results**: Tool shows 0 issues/PRs but you expect results
- Solution: Check the date filter - GitHub searches use creation/closure dates
- Verify: Ensure you're searching for the correct username

### General Issues

**Build Errors**: NuGet package warnings about vulnerabilities
- Note: These are warnings and don't affect functionality
- Solution: Update packages when newer versions become available

## Development

### Project Structure
```
ConnectData.sln
src/
├── ConnectData/
│   ├── ConnectData.csproj
│   ├── Program.cs
│   └── [other source files]
```

### Building from Source
```bash
# Debug build
dotnet build

# Release build
dotnet build -c Release

# Run tests (if any)
dotnet test
```

### Contributing

1. Fork the repository
2. Create a feature branch
3. Make your changes
4. Test thoroughly
5. Submit a pull request

## License

[Include your license information here]

## Support

For issues and questions:
1. Check the troubleshooting section above
2. Review Azure DevOps and GitHub authentication setup
3. File an issue in the repository with detailed error messages and steps to reproduce