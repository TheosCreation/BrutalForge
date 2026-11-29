package com.brutalforge.rider;

import java.io.StringReader;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;
import javax.xml.parsers.DocumentBuilderFactory;
import org.w3c.dom.Document;
import org.w3c.dom.Element;
import org.xml.sax.InputSource;

/** Keeps existing solution text intact, including unrelated projects and comments. */
final class SolutionLayout {
    static Document parse(String xml) throws Exception {
        var factory = DocumentBuilderFactory.newInstance();
        factory.setFeature("http://apache.org/xml/features/disallow-doctype-decl", true);
        return factory.newDocumentBuilder().parse(new InputSource(new StringReader(xml.replace("\uFEFF", ""))));
    }

    static List<String> projects(Path solution, Path gameSolution) throws Exception {
        var result = new ArrayList<String>();
        var nodes = parse(Files.readString(gameSolution)).getElementsByTagName("Project");
        for (int i = 0; i < nodes.getLength(); i++) {
            var project = gameSolution.getParent().resolve(((Element)nodes.item(i)).getAttribute("Path").replace('\\', '/')).normalize();
            if (!project.startsWith(gameSolution.getParent()) || !Files.isRegularFile(project))
                throw new IllegalArgumentException("Generated project is missing or outside the game: " + project);
            result.add(solution.getParent().relativize(project).toString().replace('\\', '/'));
        }
        if (result.size() != 3) throw new IllegalArgumentException("Expected the Game, Editor and Player projects.");
        return result;
    }

    static String addGame(String xml, String name, List<String> projects) throws Exception {
        if (!name.matches("[A-Za-z_][A-Za-z0-9_]*")) throw new IllegalArgumentException("Use a C# identifier for the game name.");
        var document = parse(xml);
        if (!document.getDocumentElement().getTagName().equals("Solution"))
            throw new IllegalArgumentException("The open solution must use the .slnx format.");
        var folders = document.getElementsByTagName("Folder");
        String folder = "/Games/" + name + "/";
        for (int i = 0; i < folders.getLength(); i++)
            if (((Element)folders.item(i)).getAttribute("Name").equalsIgnoreCase(folder))
                throw new IllegalArgumentException("The solution already contains " + folder);
        var existing = document.getElementsByTagName("Project");
        for (int i = 0; i < existing.getLength(); i++) {
            String path = ((Element)existing.item(i)).getAttribute("Path").replace('\\', '/');
            for (String project : projects)
                if (project.equalsIgnoreCase(path)) throw new IllegalArgumentException("Project already belongs to the solution: " + path);
        }
        var newline = xml.contains("\r\n") ? "\r\n" : "\n";
        var block = new StringBuilder("  <Folder Name=\"").append(folder).append("\">").append(newline);
        for (String project : projects)
            block.append("    <Project Path=\"").append(escape(project)).append("\" />").append(newline);
        block.append("  </Folder>").append(newline);
        int end = xml.lastIndexOf("</Solution>");
        if (end < 0) {
            // An empty solution may be serialized as <Solution />.
            if (document.getDocumentElement().hasChildNodes()) throw new IllegalArgumentException("Cannot locate the solution closing tag.");
            String result = "<Solution>" + newline + block + "</Solution>" + newline;
            parse(result);
            return result;
        }
        String result = xml.substring(0, end) + block + xml.substring(end);
        parse(result);
        return result;
    }

    private static String escape(String value) {
        return value.replace("&", "&amp;").replace("\"", "&quot;").replace("<", "&lt;").replace(">", "&gt;");
    }
}
