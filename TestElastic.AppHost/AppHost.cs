var builder = DistributedApplication.CreateBuilder(args);

// Define the first Elasticsearch node
var elasticsearchNode1 = builder.AddElasticsearch("elasticsearch-node1")
    .WithEnvironment("cluster.name", "my-elasticsearch-cluster")
    .WithEnvironment("node.name", "node1")
    .WithEnvironment("discovery.type", "multi-node")
    .WithEnvironment("discovery.seed_hosts", "elasticsearch-node2:9300")
    .WithEnvironment("cluster.initial_master_nodes", "node1,node2")
    .WithEnvironment("xpack.security.enabled", "false")
    .WithEnvironment("ES_JAVA_OPTS", "-Xms512m -Xmx512m");

// Define the second Elasticsearch node
var elasticsearchNode2 = builder.AddElasticsearch("elasticsearch-node2")
    .WithEnvironment("cluster.name", "my-elasticsearch-cluster")
    .WithEnvironment("node.name", "node2")
    .WithEnvironment("discovery.type", "multi-node")
    .WithEnvironment("discovery.seed_hosts", "elasticsearch-node1:9300")
    .WithEnvironment("cluster.initial_master_nodes", "node1,node2")
    .WithEnvironment("xpack.security.enabled", "false")
    .WithEnvironment("ES_JAVA_OPTS", "-Xms512m -Xmx512m");

// Add Kibana and connect it to both Elasticsearch nodes
var kibana = builder.AddContainer("kibana", "docker.elastic.co/kibana/kibana")
    .WithImageTag("8.11.0")
    .WithEnvironment("ELASTICSEARCH_HOSTS", "[\"http://elasticsearch-node1:9200\",\"http://elasticsearch-node2:9200\"]")
    .WithHttpEndpoint(targetPort: 5601)
    .WithReference(elasticsearchNode1)
    .WaitFor(elasticsearchNode1)
    .WithReference(elasticsearchNode2)
    .WaitFor(elasticsearchNode2);

var apiService = builder.AddProject<Projects.TestElastic_ApiService>("apiservice")
    .WithHttpHealthCheck("/health")
    .WithReference(elasticsearchNode1);

builder.AddProject<Projects.TestElastic_Web>("webfrontend")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health")
    .WithReference(apiService)
    .WaitFor(apiService);

builder.Build().Run();
