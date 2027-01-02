pipeline {
    agent { label 'candle-forge-linux' }

    options {
        // Skip the default checkout, disable concurrent builds, set a timeout, and configure build discarding
        skipDefaultCheckout()
        disableConcurrentBuilds()
        timeout(time: 20, unit: 'MINUTES')
        buildDiscarder(logRotator(numToKeepStr: '20', artifactNumToKeepStr: '10'))
    }

    environment {
        DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        DOTNET_NOLOGO = '1'
    }

    stages {
        stage('Checkout') {
            // Checkout the source code from the repository
            steps {
                deleteDir()
                checkout scm
            }
        }
        stage('Prerequisites') {
            // Ensure required tools and dependencies are available
            steps {
                sh '''
                    set -eu
                    dotnet --version
                    flyway -v
                    python3 --version
                    command -v systemd-analyze rsync flock > /dev/null
                    echo "Frontend Node.js baseline: $(cat src/CandleForge.Admin/.nvmrc)"
                    node --version
                    npm --version
                    docker info > /dev/null
                '''
            }
        }
        stage('Build') {
            // Build the project using the .NET SDK
            steps {
                sh '''
                    set -eu
                    dotnet restore CandleForge.slnx
                    dotnet build CandleForge.slnx --configuration Release --no-restore
                '''
            }
        }
        stage('Frontend build') {
            steps {
                dir('src/CandleForge.Admin') {
                    sh '''
                        set -eu
                        npm ci --no-audit --no-fund --engine-strict
                        npm test
                        npm run build
                    '''
                }
            }
        }
        stage('Unit and adapter tests') {
            // Run unit and adapter tests for the project
            steps {
                sh '''
                    set -eu
                    dotnet test CandleForge.slnx --configuration Release --no-build \
                        --filter 'FullyQualifiedName!~CandleForge.Tests.PostgresTests' \
                        --logger 'trx;LogFileName=unit.trx' --results-directory TestResults/unit
                    python3 ci/verify-test-results.py TestResults/unit/unit.trx
                '''
            }
        }
        stage('Deployment script tests') {
            steps {
                sh 'bash ci/test-deploy-web.sh && bash ci/test-deploy-market-data.sh && bash ci/test-market-data-systemd.sh'
            }
        }
        stage('PostgreSQL integration tests') {
            // Run integration tests against a PostgreSQL database
            steps {
                sh 'bash ci/test-postgres.sh'
            }
        }
        stage('Release artifact') {
            steps {
                // Release the artifact for the current commit
                sh '''
                    set -eu
                    commit=$(git rev-parse HEAD)
                    dotnet publish src/CandleForge/CandleForge.csproj --configuration Release \
                        --no-restore --self-contained false --output artifacts/publish
                    bash ci/package-market-data.sh
                    printf '%s\\n' "$commit" > artifacts/publish/COMMIT
                    tar -czf "artifacts/candle-forge-${commit}.tar.gz" -C artifacts/publish .
                '''
                archiveArtifacts artifacts: 'artifacts/*.tar.gz', fingerprint: true
            }
        }
        stage('Deploy web application') {
            when {
                allOf {
                    not { changeRequest() }
                    expression {
                        currentBuild.currentResult == 'SUCCESS' &&
                            (env.BRANCH_NAME == 'develop' ||
                                ((env.TAG_NAME ?: '') ==~ /^v[0-9]+\.[0-9]+\.[0-9]+$/))
                    }
                }
            }
            steps {
                script {
                    if (env.TAG_NAME) {
                        // checkout scm does not retain its credentials for later shell commands.
                        def checkoutCredentialsId = scm.userRemoteConfigs[0].credentialsId
                        if (!checkoutCredentialsId) {
                            error('Release verification requires the HTTPS checkout credentials configured in Branch Sources.')
                        }
                        withCredentials([gitUsernamePassword(
                            credentialsId: checkoutCredentialsId,
                            gitToolName: scm.gitTool ?: 'Default'
                        )]) {
                            sh '''
                                set -eu
                                export GIT_TERMINAL_PROMPT=0
                                if [ "$(git rev-parse --is-shallow-repository)" = true ]; then
                                    git fetch --unshallow origin +refs/heads/main:refs/remotes/origin/main
                                else
                                    git fetch origin +refs/heads/main:refs/remotes/origin/main
                                fi
                                git merge-base --is-ancestor HEAD refs/remotes/origin/main
                            '''
                        }
                    }
                    sh '''
                        set -eu
                        dotnet publish src/CandleForge.Api/CandleForge.Api.csproj \
                            --configuration Release --no-restore --self-contained false \
                            --output artifacts/api
                    '''
                    def deploymentEnvironment = env.TAG_NAME ? 'production' : 'staging'
                    withCredentials([file(
                        credentialsId: "candleforge-${deploymentEnvironment}-flyway",
                        variable: 'FLYWAY_DEPLOY_CONFIG'
                    )]) {
                        // Keep secrets in the bound file; never interpolate its contents into shell commands.
                        withEnv(["DEPLOYMENT_ENVIRONMENT=${deploymentEnvironment}"]) {
                            sh 'bash ci/deploy-web.sh "$DEPLOYMENT_ENVIRONMENT"'
                        }
                    }
                    withEnv(["DEPLOYMENT_ENVIRONMENT=${deploymentEnvironment}"]) {
                        sh 'bash ci/deploy-market-data.sh "$DEPLOYMENT_ENVIRONMENT"'
                    }
                }
            }
        }
    }

    post {
        always {
            script {
                // Archive test results if they exist
                if (fileExists('TestResults/unit/unit.trx') || fileExists('TestResults/postgres/postgres.trx')) {
                    mstest testResultsFile: 'TestResults/**/*.trx', failOnError: true
                    archiveArtifacts artifacts: 'TestResults/**/*.trx', allowEmptyArchive: false
                }
            }
        }
        cleanup {
            // Also clean up if Jenkins interrupts the integration-test shell.
            sh '''
                set -eu
                if [ -s .ci-postgres.cid ]; then
                    container=$(cat .ci-postgres.cid)
                    if docker container inspect "$container" > /dev/null 2>&1; then
                        docker rm --force --volumes "$container" > /dev/null
                    fi
                    rm -f .ci-postgres.cid
                fi
            '''
        }
    }
}
